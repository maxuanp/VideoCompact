using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using System.Globalization;

partial class Engine{
    record Measurement(double Score,double Ssim,double P5,long Bytes);
    record Point(int Q,int Mode,double Score,double Ssim,double P5,long Bytes,double Margin);
    record Portion(long Video,long All,long Source,double Seconds);
    static readonly long build=new FileInfo(Path.Combine(tools,"ffmpeg.exe")).LastWriteTimeUtc.Ticks;
    static string Identity(FileInfo f)=>JsonSerializer.Serialize(new{v=40,f.FullName,f.Length,f.LastWriteTimeUtc,build});
    string DecisionKey(FileInfo f,Thresholds l)=>JsonSerializer.Serialize(new{file=Identity(f),opt.Codec,l,opt.Ssim,opt.P5,opt.Audio,opt.Adaptive,opt.Policy,cfg.Depth,cfg.Strategy,cfg.Fast,cfg.HardwareDecode,cfg.Cuda,backend=cudaTool});
    T Remember<T>(string bucket,string key,Func<T> make) where T:class{
        Check();
        if(!opt.ForceTrial && db.Get<T>(bucket,key) is T cached)return cached;
        var data=make();
        db.Set(bucket,key,data);
        return data;
    }
    static string[] Tuning(int mode)=>mode switch{
        1=>["-rc-lookahead","24"],
        2=>["-rc-lookahead","24","-spatial-aq","1","-temporal-aq","1"],
        3=>["-rc-lookahead","24","-multipass","qres"],
        _=>[]
    };
    internal static string ModeName(int mode)=>new[]{"P6","P6 前瞻","P6 前瞻 AQ","P7 前瞻多遍"}[mode%10]+(mode>=10?" 10bit":" 8bit");
    static string Model(Video v)=>Math.Max(v.Width,v.Height)>=3800&&Math.Min(v.Width,v.Height)>=1600?"vmaf_4k_v0.6.1":"vmaf_v0.6.1";
    Point TestPoint(FileInfo f,Video v,string temp,string codec,int mode,int q,double[] starts,double len,Thresholds limits,List<string> trace){
        double mean=100,ssim=1,p5=100,margin=0;long bytes=0;
        events?.Live?.Invoke(f.FullName,$"{codec.Split('_')[0]}  CQ {q}  {ModeName(mode)}");
        Task<Measurement> pending=null;
        void Collect(){
            if(pending==null)return;
            var task=pending;pending=null;
            var m=task.GetAwaiter().GetResult();
            mean=Math.Min(mean,m.Score);ssim=Math.Min(ssim,m.Ssim);p5=Math.Min(p5,m.P5);bytes+=m.Bytes;
            margin=Math.Min(mean-limits.Vmaf,Math.Min((ssim-limits.Ssim)*250,p5-opt.P5));
        }
        try{
            for(int i=0;i<starts.Length;i++){
                Check();
                double start=starts[i];
                var id=JsonSerializer.Serialize(new{file=Identity(f),codec,mode,q,start,len,model=Model(v),gpu=cudaTool!=null,cfg.HardwareDecode});
                if(!opt.ForceTrial&&db.Get<Measurement>("scores",id) is Measurement cached){
                    Collect();if(margin<0)break;
                    pending=Task.FromResult(cached);continue;
                }
                // Only one score file is in use per source. Encode the next sample while scoring.
                string clip=Path.Combine(temp,"quality"+i+".mkv");
                var input=current.Value.Read(start,len);
                try{
                    FF([..input,"-t",Num(len),"-map","0:v:0",..Encode(codec,q,mode),clip]);
                    Collect();if(margin<0){File.Delete(clip);break;}
                    pending=Task.Run(()=>{
                        try{
                            var r=ComparePair(["-i",clip,..input],v,temp,len,false);
                            var m=new Measurement(r.Mean,r.Ssim,r.P5,new FileInfo(clip).Length);
                            db.Set("scores",id,m);return m;
                        }finally{File.Delete(clip);}
                    });
                }catch{File.Delete(clip);throw;}
                if(i==0||DiskBusy()){Collect();if(margin<0)break;}
            }
        }finally{Collect();}
        trace.Add($"{ModeName(mode)}  CQ {q}   VMAF {mean:F2}   P5 {p5:F2}   SSIM {ssim:F4}   {(margin>=0?"达标":"未达标")}");
        return new(q,mode,mean,ssim,p5,bytes,margin);
    }
    Point Search(FileInfo f,Video v,string temp,string codec,int mode,double[] starts,double len,Thresholds limits,List<string> trace,int first=20){
        int top=codec=="av1_nvenc"?48:38;
        Point lo=null,hi=null;int q=Math.Clamp(first,14,top);
        while(true){
            var p=TestPoint(f,v,temp,codec,mode,q,starts,len,limits,trace);
            if(p.Margin>=0)lo=p;else hi=p;
            if(lo?.Q==top||hi?.Q==14)break;
            if(lo==null)q=14;
            else if(hi==null)q=top;
            else{
                int span=hi.Q-lo.Q;
                if(span<=1)break;
                int guard=Math.Max(1,span/4);
                q=lo.Q+Math.Clamp((int)Math.Round(span*lo.Margin/(lo.Margin-hi.Margin)),guard,span-guard);
            }
        }
        return lo;
    }
    static string Family(Video v,string codec,int depth)=>$"{v.Codec}|{v.Width}x{v.Height}|{Math.Round(v.Fps)}|{Math.Round(v.Rate/2)}|{codec}|{depth}";
    Decision Optimize(FileInfo f,Video v,string key,string temp,string codec,double[] times,Thresholds limits){
        double len=Math.Min(6,v.Duration/5);
        string name=codec.Split('_')[0];
        List<string> trace=[$"{name}  {Model(v)}   门槛 VMAF {limits.Vmaf} / P5 {opt.P5} / SSIM {limits.Ssim:F3}"];
        log($"{f.Name}  {name}  插值搜索");
        List<Point> finalists=[];
        foreach(int depth in cfg.Depth switch{1=>new[]{10},2=>new[]{0,10},_=>new[]{0}}){
            var modes=(opt.Adaptive?new[]{0,1,2,3}:new[]{0}).Select(i=>i+depth).ToList();
            string family=Family(v,codec,depth);
            int seed=opt.ForceTrial?0:db.Get<int>("seed-v5",family);
            if(seed<14)seed=codec=="av1_nvenc"?35:27;
            if(cfg.Fast&&modes.Count>1){
                List<(int mode,double value)> ranked=[];
                foreach(int m in modes){
                    try{
                        var shortPoint=TestPoint(f,v,temp,codec,m,seed,[times[0],times[^1]],Math.Min(1.25,len),limits,trace);
                        ranked.Add((m,shortPoint.Margin<0?1e12-shortPoint.Margin:shortPoint.Bytes));
                    }catch(IOException e)when(e is not DriveNotFoundException){trace.Add(e.Message);}
                }
                modes=[depth,..ranked.Where(x=>x.mode!=depth).OrderBy(x=>x.value).Take(1).Select(x=>x.mode)];
            }
            foreach(int mode in modes){
                try{
                    var point=Search(f,v,temp,codec,mode,times,len,limits,trace,seed);
                    if(point!=null)finalists.Add(point);
                }catch(IOException e)when(e is not DriveNotFoundException){trace.Add(ModeName(mode)+" 不可用 "+e.Message);}
            }
        }
        if(finalists.Count==0)return new(key,0,name+"  画质未达标或编码器不支持",1,codec,0,0,v,times,Trace:string.Join("\n",trace));
        var candidates=new List<Decision>();
        foreach(var candidate in finalists){
            try{candidates.Add(ForecastFile(f,v,temp,codec,key,times,candidate,trace));}
            catch(IOException e)when(e is not DriveNotFoundException){trace.Add(e.Message);}
        }
        if(candidates.Count==0)throw new IOException("所有候选参数均无法完成容量预测");
        return Choose(candidates,limits) with{Trace=string.Join("\n",trace)};
    }
    Decision Choose(IEnumerable<Decision> candidates,Thresholds limits){
        var sorted=candidates.OrderBy(x=>x.Ratio).ToList();
        var valid=sorted.Where(x=>x.Cq>0).ToList();
        if(valid.Count==0)return sorted.First();
        var meets=valid.Where(x=>x.Ratio<=1-limits.Save/100d).ToList();
        if(meets.Count==0)return valid.First();
        if(cfg.Strategy==1)return meets.OrderByDescending(x=>x.Score+.2*x.LowScore+10*x.Ssim).First();
        if(cfg.Strategy==2)return meets.First();
        double fastest=meets.Min(x=>x.Cost);
        return meets.OrderBy(x=>x.Ratio+.006*(100-x.Score)+.002*(100-x.LowScore)+.01*Math.Min(3,x.Cost/Math.Max(.001,fastest))).First();
    }
    Portion Slice(FileInfo f,string temp,string codec,Point p,double start,double len){
        string id=JsonSerializer.Serialize(new{file=Identity(f),codec,p.Mode,p.Q,start,len,opt.Audio});
        return Remember("portions",id,()=>{
            string clip=Path.Combine(temp,"uniform.mkv");
            try{
                var v=Remember("probe",Identity(f)+"|"+opt.Audio,()=>Probe(f.FullName));
                var timer=Stopwatch.StartNew();
                FF(["-protocol_whitelist","file","-ss",Num(start),"-i",f.FullName,"-t",Num(len),"-map","0:v:0","-map","0:a?",
                    "-map_metadata","-1","-copypriorss","0","-c:a","copy",..v.AudioArgs,..Encode(codec,p.Q,p.Mode),clip]);
                timer.Stop();
                var packets=Run("ffprobe",["-v","error","-select_streams","v:0","-show_packets","-show_entries","packet=size","-of","csv=p=0",clip]);
                var sizes=packets.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(x=>Parse(x.Split(',')[0])).Where(x=>x>0).ToArray();
                if(sizes.Length<Math.Max(2,len*v.Fps*.8))throw new InvalidDataException("容量采样不完整");
                var source=Remember("source-packets",Identity(f)+"|"+Num(start)+"|"+Num(len),()=>{
                    var raw=Run("ffprobe",["-v","error","-protocol_whitelist","file","-read_intervals",Num(start)+"%"+Num(start+len+.25),"-select_streams","v:0","-show_packets","-show_entries","packet=pts_time,size","-of","csv=p=0",f.FullName]);
                    var a=raw.Split('\n').Select(x=>x.Split(',')).Where(x=>x.Length>=2&&x[0]!="N/A"&&Parse(x[0])>=start&&Parse(x[0])<start+len).ToArray();
                    return new long[]{Math.Abs(a.Length-sizes.Length)<=Math.Max(2,sizes.Length*.05)?(long)a.Sum(x=>Parse(x[1])):0};
                });
                return new Portion((long)sizes.Sum(),new FileInfo(clip).Length,source[0],timer.Elapsed.TotalSeconds);
            }finally{File.Delete(clip);}
        });
    }
    Decision ForecastFile(FileInfo f,Video v,string temp,string codec,string key,double[] times,Point p,List<string> trace){
        int count=Math.Clamp((int)Math.Ceiling(v.Duration/900),6,12);
        double len=Math.Min(6,v.Duration/count);
        List<Portion> parts=[];
        for(int i=0;i<count;i++){
            events?.Live?.Invoke(f.FullName,$"{codec.Split('_')[0]} 容量 {i+1}/{count}");
            parts.Add(Slice(f,temp,codec,p,v.Duration*(i+.5)/count-len/2,len));
        }
        double scale=v.Duration/(count*len),durationEstimate=parts.Sum(x=>x.Video)*scale;
        double other=parts.Sum(x=>x.All-x.Video)*scale;
        double known=f.Length-v.Rate*1e6*v.Duration/8;
        if(v.AudioArgs.Length==0&&known>1)other=known;
        var valid=parts.Where(x=>x.Source>0).ToArray();
        bool paired=valid.Length>=count*.75;
        double originalVideo=known>1?f.Length-known:Math.Max(1,f.Length-other);
        double pairedEstimate=paired?originalVideo*valid.Sum(x=>(double)x.Video)/valid.Sum(x=>x.Source):durationEstimate;
        double projected=(durationEstimate+pairedEstimate)/2;
        double avg=parts.Average(x=>x.Video);
        double dispersion=Math.Sqrt(parts.Average(x=>Math.Pow(x.Video/avg-1,2))/count);
        var history=db.All<Past>("errorsize:"+codec,100);
        double historical=history.Count>=5?history.Average(x=>x.Error):.12;
        double spread=Math.Clamp(Math.Max(Math.Abs(durationEstimate-pairedEstimate)/(2*projected),Math.Max(historical,dispersion)),.05,.9);
        string confidence=!paired||spread>.25?"低":spread>.1||history.Count<5?"中":"高";
        long predicted=checked((long)Math.Round(projected+other));
        double ratio=predicted/(double)f.Length;
        string summary=$"{codec.Split('_')[0]} CQ {p.Q} {ModeName(p.Mode)}  VMAF {p.Score:F2}  P5 {p.P5:F2}  SSIM {p.Ssim:F4}  预计{(ratio<=1?"节省":"增加")} {Math.Abs(1-ratio):P1}";
        trace.Add($"{count} 段   时长法 {(durationEstimate+other)/1e6:F2} MB   比例法 "+(paired?$"{(pairedEstimate+other)/1e6:F2} MB":"样本不足，采用时长法"));
        trace.Add($"历史误差样本 {history.Count}   参考波动 ±{spread:P1}   可信度 {confidence}   {summary}");
        return new(key,p.Q,summary,ratio,codec,p.Score,p.Ssim,v,times,p.Q,predicted,projected*8/v.Duration/1e6,string.Join("\n",trace),count,p.P5,Model(v),p.Mode,(long)(predicted*(1-spread)),(long)(predicted*(1+spread)),confidence,Cost:parts.Sum(x=>x.Seconds));
    }
}
