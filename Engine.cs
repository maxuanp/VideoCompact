using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

partial class Engine(Options opt,Action<string> log,Action<int,int,long> progress,CancellationToken batchToken,ManualResetEventSlim gate,Events events=null)
{
    readonly Advanced cfg=opt.Advanced??new();
    const long GB=1L<<30;
    internal static readonly string tools=FindTools();
    static string FindTools(){
        string configured=Environment.GetEnvironmentVariable("VIDEOCOMPACT_FFMPEG_DIR");
        if(!string.IsNullOrWhiteSpace(configured)&&Path.IsPathFullyQualified(configured))return configured;
        try{
            string config=Path.Combine(AppContext.BaseDirectory,"ffmpeg-dir.txt");
            if(File.Exists(config)){
                string path=File.ReadAllText(config).Trim();
                if(Path.IsPathFullyQualified(path))return path;
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
        return AppContext.BaseDirectory;
    }
    static readonly HashSet<string> formats=new(".mp4 .mkv .avi .mov .m4v .ts .wmv .flv .mpg .mpeg .webm .m2ts .rmvb".Split(' '),StringComparer.OrdinalIgnoreCase);
    Library db;
    readonly string job=opt.BatchId??Guid.NewGuid().ToString("N");
    internal static bool IsMedia(string path)=>formats.Contains(Path.GetExtension(path));
    readonly object sync=new();
    public int Failures=>fail;
    public int Completed=>pass;
    public int Scanned {get;private set;}
    public long Saved=>saved;
    public void Inspect(List<FileInfo> files){
        int i=0;
        foreach(var f in files){
            Check();
            try{
                var v=Probe(f.FullName);
                events?.Row(new(f.FullName,f.Length,v,State:v.Hdr?"HDR 保护":"已分析",Detail:$"{f.FullName}   {v.Fps:F2} fps   {v.Rate:F1} Mbps",SourceTicks:f.LastWriteTimeUtc.Ticks));
                pass++;
            }catch(OperationCanceledException){throw;}
            catch(Exception e){fail++;events?.Row(new(f.FullName,0,State:"失败",Detail:e.Message));}
            progress(++i,files.Count,0);
        }
    }
    public static List<Item> History(string output,CancellationToken token){
        Dictionary<string,Item> last=new(StringComparer.OrdinalIgnoreCase);
        string legacy=Path.Combine(output,"history.jsonl");
        if(File.Exists(legacy))foreach(string line in File.ReadLines(legacy)){
            token.ThrowIfCancellationRequested();
            try{
                var it=JsonSerializer.Deserialize<Item>(line);
                if(it!=null&&(!last.TryGetValue(it.Path,out var prev)||prev.Size==0||it.Size>0))last[it.Path]=it;
            }catch(JsonException){}
        }
        if(File.Exists(Path.Combine(output,Library.Name))){
            using var store=new Library(output);
            foreach(var item in store.All<Item>("history")){
                token.ThrowIfCancellationRequested();
                if(!last.TryGetValue(item.Path,out var prev)||prev.Size==0||item.Size>0)last[item.Path]=item;
            }
        }
        return last.Values.Select(it=>{
            token.ThrowIfCancellationRequested();
            return Integrity.Inspect(it);
        }).ToList();
    }
    internal static bool CopyMatches(Item it){
        if(string.IsNullOrWhiteSpace(it.Target))return false;
        try{
            var file=new FileInfo(it.Target);
            return file.Exists&&file.Length==it.Size&&(it.TargetTicks==0||file.LastWriteTimeUtc.Ticks==it.TargetTicks);
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return false;}
    }
    void Report(Item item){
        if(item.State is "验收未过" or "试压通过" or "已生成" or "失败" or "跳过" or "已验证" or "待复核" or "副本异常" or "原片已变化")
            db.FinishItem(job,item);
        events?.Row(item);
    }
    string[] Codecs=>opt.Codec=="auto"?["av1_nvenc","hevc_nvenc"]:[opt.Codec];
    string root,dest;
    Pending batch;
    DiskBudget budget;
    long saved;
    int pass,fail,skip;
    static string Num(double n)=>n.ToString("0.######",CultureInfo.InvariantCulture);
    static double Parse(string s)=>double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n)?n:0;
    static string Normalize(string p)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.Trim()));
    static bool Under(string p,string parent)=> (p+@"\").StartsWith(Path.EndsInDirectorySeparator(parent)?parent:parent+@"\",StringComparison.OrdinalIgnoreCase);
    void Check(){gate.Wait(token);events?.Wait();gate.Wait(token);localJob.Value?.Wait();token.ThrowIfCancellationRequested();}
    string Run(string app,string[] args,bool errors=false,string cwd=null)
    {
        token.ThrowIfCancellationRequested();
        using var access=LimitRead(args);
        var info=new ProcessStartInfo(Path.IsPathFullyQualified(app)?app:Path.Combine(tools,app+".exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=cwd??tools};
        foreach(var a in args) info.ArgumentList.Add(a);
        using var p=Process.Start(info);
        using var cancel=token.Register(()=>{try{p.Kill(true);}catch{}});
        var output=p.StandardOutput.ReadToEndAsync();
        var err=p.StandardError.ReadToEndAsync();
        if(dest!=null && app=="ffmpeg" && formats.Contains(Path.GetExtension(args.Last()))){
            try{while(!p.WaitForExit(1000))Space(0);}
            catch{if(!p.HasExited)p.Kill(true);p.WaitForExit();throw;}
        }
        p.WaitForExit();
        token.ThrowIfCancellationRequested();
        var stderr=err.Result;
        if(p.ExitCode!=0) throw new IOException(string.Join(" ",stderr.Split('\n',StringSplitOptions.RemoveEmptyEntries).TakeLast(5)).Trim());
        return errors?stderr:output.Result;
    }
    string FF(params string[] a)=>Run("ffmpeg",["-nostdin","-n","-hide_banner","-nostats","-v","error","-xerror",..a]);
    static string[] Encode(string codec,int q,int mode=0)=>["-c:v",codec,"-preset",(mode%10==3?"p7":"p6"),..Tuning(mode%10),"-highbitdepth",mode>=10?"1":"0","-rc","vbr","-cq",q.ToString(),"-b:v","0","-pix_fmt","yuv420p","-fps_mode","passthrough"];
    public void TestGpu(){
        PrepareBackend();
        foreach(string c in new[]{"av1_nvenc","hevc_nvenc","h264_nvenc"}){
            try{FF("-f","lavfi","-i","testsrc2=s=1280x720","-frames:v","12","-c:v",c,"-preset","p6","-rc","vbr","-cq","20","-b:v","0","-f","null","-");log(c+"   编码通过");}
            catch(IOException e){log(c+"   不可用 "+e.Message);}
        }
    }
    internal Video Probe(string file){
        var data=JsonNode.Parse(Run("ffprobe",["-v","error","-protocol_whitelist","file","-show_streams","-show_format","-of","json",file]));
        var streams=data["streams"].AsArray();
        var vs=streams.Where(x=>x["codec_type"]?.ToString()=="video").ToList();
        if(vs.Count!=1)throw new InvalidDataException("多视频轨、附带封面或缺少视频轨");
        var v=vs[0];
        string Get(string key)=>v[key]?.ToString()??"";
        double duration=Parse(data["format"]?["duration"]?.ToString());
        if(duration<=0)throw new InvalidDataException("时长未知");
        var fps=Get("avg_frame_rate").Split('/');
        var rate=Parse(Get("bit_rate"));
        if(rate==0)rate=new FileInfo(file).Length*8d/duration;
        bool hdr=Get("color_transfer") is "smpte2084" or "arib-std-b67" || Get("color_primaries")=="bt2020" || Regex.IsMatch(Get("side_data_list"),"DOVI|Mastering display|Content light|HDR",RegexOptions.IgnoreCase);
        bool safe=!hdr&&Get("pix_fmt")=="yuv420p" && Get("field_order") is "progressive" or "" or "unknown"
           && Get("color_transfer") is not ("smpte2084" or "arib-std-b67")
           && v["side_data_list"]==null && v["disposition"]?["attached_pic"]?.ToString()!="1"
           && streams.All(x=>x["codec_type"]?.ToString() is "video" or "audio" or "subtitle" or "attachment");
        List<string> audioArgs=[];
        string Tracks(bool convert){
            List<string> tracks=[];int i=0;
            foreach(var x in streams.Where(x=>x!=v)){
                string type=x["codec_type"]?.ToString(),codec=x["codec_name"]?.ToString();
                if(type=="audio"){
                    int channels=(int)Parse(x["channels"]?.ToString());
                    if(convert && channels is 1 or 2 && (Parse(x["bit_rate"]?.ToString())>=384000 || codec is "flac" or "alac" or "wavpack" || codec.StartsWith("pcm_"))){
                        audioArgs.AddRange([$"-c:a:{i}","aac",$"-b:a:{i}",channels==1?"128k":"224k"]);
                        codec="aac";
                    }
                    codec+="-"+channels;i++;
                }
                tracks.Add(type+"-"+codec);
            }
            return string.Join(",",tracks.Order());
        }
        return new(Get("codec_name"),(int)Parse(Get("width")),(int)Parse(Get("height")),duration,rate/1e6,
            fps.Length==2&&Parse(fps[1])>0?Parse(fps[0])/Parse(fps[1]):0,Tracks(false),safe,hdr,Tracks(opt.Audio),audioArgs.ToArray(),Get("pix_fmt").Contains("10"));
    }
    // Pick one challenging window in each third. Measure texture, motion and shadow detail.
    double[] SampleTimes(FileInfo f,Video v,string temp){
        double len=Math.Min(6,v.Duration/5);
        List<double> starts=[];
        for(int group=0;group<3;group++){
            double best=-1,chosen=0;
            for(int i=0;i<3;i++){
                Check();
                double t=(v.Duration-len)*(group*3+i+.5)/9;
                string raw=Path.Combine(temp,$"scan{group}{i}.gray");
                FF("-protocol_whitelist","file","-ss",Num(t+len*.35),"-i",f.FullName,"-t","0.8","-map","0:v:0","-vf","fps=6,scale=160:90,format=gray","-f","rawvideo",raw);
                var pixels=File.ReadAllBytes(raw);
                const int frame=160*90;
                if(pixels.Length<frame*2)continue;
                double score=0;
                for(int j=frame;j<pixels.Length;j++){
                    double texture=j%160==0?0:Math.Abs(pixels[j]-pixels[j-1]);
                    double motion=Math.Abs(pixels[j]-pixels[j-frame]);
                    score+=(texture+motion)*(pixels[j]<72?1.65:1);
                }
                score/=pixels.Length-frame;
                if(score>best){best=score;chosen=t;}
            }
            if(best<0)throw new InvalidDataException("采样帧不足");
            starts.Add(chosen);
        }
        return starts.ToArray();
    }
    Decision Trial(FileInfo f,Video v,string key,string temp,Thresholds limits){
        int edge=Math.Min(v.Width,v.Height);
        double minRate=(edge>=2000?22:edge>=1400?13:edge>=1000?8:edge>=700?5:3)*Math.Max(1,v.Fps/40);
        string why=v.Hdr?"HDR 或广色域保护":!v.Safe?"保护特殊格式或高位深":
            v.Duration<15||v.Fps<=0?"过短或帧率异常":
            opt.Policy!=Screening.IncludeEfficient && v.Codec is "hevc" or "av1" or "vp9"?"已高效编码，可选择「含高效编码」试压":
            opt.Policy==Screening.HighRate && v.Rate<minRate?$"低于 {minRate:F1} Mbps，可改为标准试压":"";
        if(why!="")return new(key,0,why,1,"",0,0,v,[]);
        var times=Remember("positions",Identity(f),()=>SampleTimes(f,v,temp));
        List<Decision> results=[];
        List<string> details=[];
        foreach(string codec in Codecs){
            try{
                var d=Optimize(f,v,key,temp,codec,times,limits);
                results.Add(d);details.Add(d.Description);
            }catch(IOException e) when(e is not DriveNotFoundException && Codecs.Length>1){
                details.Add(codec+" 异常 "+e.Message);
            }
        }
        if(results.Count==0)throw new IOException(string.Join("  ",details));
        var best=Choose(results,limits);
        bool pass=best.Cq>0&&best.Ratio<=1-limits.Save/100d;
        return best with{Cq=pass?best.Cq:0,Trace=string.Join(Environment.NewLine,results.Select(x=>x.Trace)),Description=(best.Cq>0&&!pass?"预计节省不足  ":"")+string.Join("  |  ",details)};
    }
    void Space(long needed){
        var drive=new DriveInfo(Path.GetPathRoot(dest));
        if(drive.AvailableFreeSpace<needed+20*GB)throw new DriveNotFoundException("输出盘空间不足，已停止。需预留 20 GiB 和当前文件的工作空间。");
    }
    string Extension(FileInfo f)=>opt.Format switch{
        Container.Mkv=>".mkv",
        Container.Original=>f.Extension.ToLowerInvariant(),
        _=>".mp4"
    };
    string OutputPath(FileInfo f,string ext){
        string rel=Path.GetRelativePath(root,f.FullName);
        return Path.Combine(dest,f.Extension.Equals(ext,StringComparison.OrdinalIgnoreCase)?rel:Path.ChangeExtension(rel,ext));
    }
    readonly HashSet<string> collisions=new(StringComparer.OrdinalIgnoreCase);
    void ProcessOne(FileInfo f){
        var rel=Path.GetRelativePath(root,f.FullName);
        var item=new Item(f.FullName,f.Length,SourceTicks:f.LastWriteTimeUtc.Ticks);
        void Show(string state,string path="",long size=0,string detail=""){
            Report(item with{State=state,Target=path,Size=size,Detail=detail,TargetTicks=size>0?File.GetLastWriteTimeUtc(path).Ticks:0});
        }
        Show("分析中");
        string ext=Extension(f);
        bool Conflict(){
            string path=OutputPath(f,ext);
            bool otherSource=!f.Extension.Equals(ext,StringComparison.OrdinalIgnoreCase)&&File.Exists(Path.ChangeExtension(f.FullName,ext));
            if(!otherSource&&!collisions.Contains(path)&&!Directory.Exists(path))return false;
            string reason="同名冲突，可能对应其他原片，请选择跟随原格式或单独处理。"+path;
            Show("跳过",detail:reason);log(reason);Interlocked.Increment(ref skip);return true;
        }
        bool fallback=(opt.Format is Container.Auto or Container.Original)&&ext!=".mkv";
        var limits=opt.Overrides?.GetValueOrDefault(f.FullName)??new Thresholds(opt.Quality,opt.Ssim,opt.Saving);
        var key=DecisionKey(f,limits);
        if((!opt.ForceTrial||opt.Full)&&Conflict())return;
        IEnumerable<string> ExistingPaths(){
            yield return OutputPath(f,ext);
            if(fallback&&!File.Exists(Path.ChangeExtension(f.FullName,".mkv")))
                yield return OutputPath(f,".mkv");
            foreach(string c in Codecs){
                string legacy=Path.Combine(dest,rel+"."+c.Split('_')[0]);
                yield return legacy+ext;
                if(fallback)yield return legacy+".mkv";
            }
        }
        if(!opt.ForceTrial||opt.Full)foreach(string existing in ExistingPaths()){
            if(File.Exists(existing)){
                var previous=db.Get<Item>("history",f.FullName);
                Item match=Integrity.SamePath(previous?.Target,existing)?Integrity.Inspect(previous):null;
                if(match!=null&&Integrity.Counted(match)){
                    Report(match);Interlocked.Increment(ref skip);
                }else{
                    string state=new FileInfo(existing).Length==0?"副本异常":match?.State is "副本异常" or "原片已变化"?match.State:"待复核";
                    Show(state,existing,0,match?.Detail??"同名文件缺少验收记录，请核对，未覆盖。");
                    Interlocked.Increment(ref fail);
                }
                return;
            }
        }
        Space(GB);
        using var session=new SampleSession(this,f);
        current.Value=session;
        var temp=Directory.CreateDirectory(Path.Combine(dest,".work-"+Guid.NewGuid().ToString("N"))).FullName;
        try{
            var v=Remember("probe",Identity(f)+"|"+opt.Audio,()=>Probe(f.FullName));
            session.Video=v;item=item with{Info=v};Show("试压中");
            var d=opt.ForceTrial?null:db.Get<Decision>("decision-v5",key);
            if(d==null){
                d=Trial(f,v,key,temp,limits);
                if(d.Cq>0&&!d.Description.Contains("异常"))db.Set("decision-v5",key,d);
                else db.Remove("decision-v5",key);
            }else log("命中相同原片与参数的试压记录，复用候选。");
            if(d.Predicted>0)db.Set("benefit",Identity(f),new Past(1-d.Ratio,0,v.Duration));
            log((d.Cq>0?"试压通过  ":"跳过  ")+d.Description);
            item=item with{Choice=d};
            if(d.Cq==0){Interlocked.Increment(ref skip);Show("跳过",detail:d.Description);return;}
            if(!opt.Full){Interlocked.Increment(ref pass);Show("试压通过",detail:d.Description);return;}
            Check();
            using var allocation=budget.Reserve(checked(f.Length*(opt.Scenes?2:1)+GB),token);
            using var sourceLock=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
            int attempts=0;
            while(true){
            string part;
            string segmented=opt.Scenes?MakeScenes(f,v,temp,limits,ref d):null;
            item=item with{Choice=d};
            while(true){
                Show("编码中");part=Path.Combine(temp,"result"+attempts+ext);
                string[] flags=ext is ".mp4" or ".m4v"
                    ? d.Codec=="hevc_nvenc"?["-f","mp4","-tag:v","hvc1"]:["-f","mp4"]
                    : [];
                log($"正在编码完整副本（{ext}）…");
                try{
                    if(segmented==null)
                        EncodeFile(f,v,["-protocol_whitelist","file","-i",f.FullName,"-map","0","-map_metadata","0","-map_chapters","0","-c","copy",..v.AudioArgs,..Encode(d.Codec,d.Cq,d.Mode),..flags,part]);
                    else JoinScenes(f,v,segmented,flags,part);
                    break;
                }catch(IOException e) when(fallback && e is not DriveNotFoundException &&
                    Regex.IsMatch(e.Message,"write header|not supported in container|not compatible|not support.*codec|codec.*not supported|muxer|output format|could not find tag|only .*supported",RegexOptions.IgnoreCase)){
                    log($"无法封装为 {ext}，改用 MKV 保留原轨道");
                    fallback=false;ext=".mkv";Check();
                    if(Conflict()){session.DropParts();return;}
                    Space(f.Length+GB);
                }
            }
            string target=OutputPath(f,ext);
            long bytes=new FileInfo(part).Length;
            if(bytes>f.Length*(1-limits.Save/100d)){session.DropParts();Interlocked.Increment(ref skip);Show("跳过",detail:"完整文件节省不足");log("完整文件节省不足，放弃副本");return;}
            Check();
            var result=Probe(part);
            if(!Integrity.Fits(v,result,d))
                throw new InvalidDataException("编码、尺寸、时长、帧率或轨道校验失败");
            CheckChapters(f.FullName,part);
            Show("校验中");log("正在完整解码校验…");
            FF("-i",part,"-map","0:v","-map","0:a?","-f","null","-");
            if(segmented!=null)VerifyScenes(f.FullName,part,v);
            Show("成品验收");
            var audit=AuditResult(f,part,temp,v,d,limits);
            d=d with{Final=audit,Trace=d.Trace+"\n"+audit.Notes};
            item=item with{Choice=d};
            log(audit.Notes);
            if(!audit.Passed){
                if(!cfg.Retry||attempts>0||d.Cq<=14){
                    session.DropParts();
                    Interlocked.Increment(ref fail);
                    Show("验收未过",detail:audit.Notes);return;
                }
                attempts++;File.Delete(part);session.DropParts();session.Edges.Clear();
                d=d with{Cq=Math.Max(14,d.Cq-Math.Clamp((int)Math.Ceiling(3+(limits.Vmaf-audit.Mean)*1.5),4,8))};
                log($"成品画质不足，重试 CQ {d.Cq}");Check();Space(f.Length+GB);continue;
            }
            Show("校验中",detail:"正在记录 SHA-256");
            item=item with{SourceHash=Integrity.Digest(f.FullName,token,Check),TargetHash=Integrity.Digest(part,token,Check)};
            var currentFile=new FileInfo(f.FullName);
            if(currentFile.Length!=f.Length||currentFile.LastWriteTimeUtc!=f.LastWriteTimeUtc)throw new IOException("原文件有变化");
            token.ThrowIfCancellationRequested();
            Check();
            if(Conflict()){session.DropParts();return;}
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Move(part,target,overwrite:false);
            Interlocked.Add(ref saved,f.Length-bytes);Interlocked.Increment(ref pass);
            db.Set("errorsize:"+d.Codec,Identity(f),new Past(1-bytes/(double)f.Length,Math.Abs(1-bytes/(double)d.Predicted),v.Duration));
            db.Set("seed-v5",Family(v,d.Codec,d.Mode>=10?10:0),d.Cq);
            db.Set("speed",Identity(f),new Past(1-bytes/(double)f.Length,0,session.Timer.Elapsed.TotalSeconds));
            Show("已生成",target,bytes,d.Description);
            session.DropParts();
            log($"已生成 {target}  比原片小 {1-bytes/(double)f.Length:P1}");
            break;
            }
        }finally{
            current.Value=null;

            foreach(var path in Directory.EnumerateFiles(temp))File.Delete(path);
            Directory.Delete(temp);
        }
    }
    public List<FileInfo> Scan(){
        root=Normalize(opt.Source);
        if(!Directory.Exists(root))throw new IOException("源目录不存在");
        log("扫描目录，按文件大小排序…");
        var list=new List<FileInfo>();
        foreach(var f in new DirectoryInfo(root).EnumerateFiles("*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint})){
            Check();
            if(formats.Contains(f.Extension)&&f.Length>0)list.Add(f);
            if(list.Count>0&&list.Count%1000==0&&formats.Contains(f.Extension)&&f.Length>0)progress(list.Count,0,0);
        }
        var files=list.OrderByDescending(f=>f.Length).ThenBy(f=>f.FullName).ToList();
        Scanned=list.Count;
        log($"共找到 {files.Count} 个视频，已全部列出。");

        return files;
    }
    public void Batch(List<FileInfo> selection=null){
        root=Normalize(opt.Source);dest=Normalize(opt.Output);
        if(!Directory.Exists(root)||!Path.IsPathFullyQualified(opt.Output)||dest.StartsWith(@"\\")||Under(dest,root)||Under(root,dest))
            throw new IOException("请选择存在的源目录和独立的本地输出目录，两者不能互相包含。");
        Directory.CreateDirectory(dest);
        budget=new DiskBudget(()=>new DriveInfo(Path.GetPathRoot(dest)).AvailableFreeSpace,20*GB);
        using var exclusive=new FileStream(Path.Combine(dest,".compact.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        using var database=new Library(dest);
        db=database;
        PrepareBackend();
        var files=selection??Scan();
        if(selection==null&&opt.Limit>0)files=files.Take(opt.Limit).ToList();
        collisions.Clear();
        var planned=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in files){
            var target=OutputPath(f,Extension(f));
            if(!planned.Add(target))collisions.Add(target);
        }
        if(opt.Prioritize){
            files=files.OrderByDescending(f=>{
                if(!f.Exists)return -1d;
                token.ThrowIfCancellationRequested();
                var prior=db.Get<Past>("benefit",Identity(f));
                return Hourly(f,prior);
            }).ToList();
        }
        if(opt.Front?.Length>0){
            var front=opt.Front.ToHashSet(StringComparer.OrdinalIgnoreCase);
            files=files.OrderByDescending(f=>front.Contains(f.FullName)).ToList();
        }
        batch=new Pending(opt with{BatchId=job,ForceTrial=false},files.Select(x=>x.FullName).ToArray(),DateTime.Now);
        if(!opt.ForceTrial)db.StartBatch(batch);
        int finished=0;
        using var localStop=new CancellationTokenSource();
        Exception fatal=null;
        void ProcessStage(int idx){
                var f=files[idx];
                using var control=new WorkSwitch(batchToken);
                localJob.Value=control;
                running[f.FullName]=control;
                try{
                    if((f.Exists&&(f.Attributes&FileAttributes.ReparsePoint)!=0)||!IsMedia(f.FullName)||!Under(f.FullName,root))throw new IOException("文件不在当前源目录内");
                    f.Refresh();
                    log($"[{idx+1}/{files.Count}] {f.Name}");

                    try{ProcessOne(f);}finally{events?.Live?.Invoke(f.FullName,"");}
                }
                catch(OperationCanceledException)when(!batchToken.IsCancellationRequested&&control.Token.IsCancellationRequested){
                    Interlocked.Increment(ref interrupted);
                    events?.Row(new(f.FullName,f.Exists?f.Length:0,State:"已中断",Detail:"已取消单项。可从未完成队列恢复。"));
                    log("单项取消  "+f.Name);
                }
                catch(DriveNotFoundException e){fatal=e;localStop.Cancel();return;}
                catch(OperationCanceledException){throw;}
                catch(Exception e){
                    Interlocked.Increment(ref fail);
                    Report(new(f.FullName,f.Exists?f.Length:0,State:"失败",Detail:e.Message));
                    log(f.Name+"  "+e.Message);
                }
                finally{running.TryRemove(f.FullName,out _);localJob.Value=null;}
                lock(sync)progress(++finished,files.Count,Interlocked.Read(ref saved));
        }
        RunPipeline(files,ProcessStage,localStop);
        if(fatal!=null)throw fatal;
        token.ThrowIfCancellationRequested();
        log($"{(opt.Full?"已生成":"试压通过")} {pass}   跳过 {skip}   失败 {fail}   副本累计比原片小 {saved/(double)GB:F2} GiB");
    }
}



