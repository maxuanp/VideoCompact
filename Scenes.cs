using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

partial class Engine{
    void EncodeFile(FileInfo f,Video v,string[] args,double offset=0){
        Check();
        var psi=new ProcessStartInfo(Path.Combine(tools,"ffmpeg.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,StandardErrorEncoding=Encoding.UTF8};
        foreach(string a in new[]{"-nostdin","-n","-hide_banner","-nostats","-v","error","-xerror","-progress","pipe:1"}.Concat(args))psi.ArgumentList.Add(a);
        using var p=Process.Start(psi);
        using var reg=token.Register(()=>{try{p.Kill(true);}catch{}});
        var err=p.StandardError.ReadToEndAsync();
        var pump=Task.Run(async()=>{
            string fps="0",speed="";double seconds=0;
            while(await p.StandardOutput.ReadLineAsync() is string line){
                var kv=line.Split('=',2);
                if(kv.Length!=2)continue;
                switch(kv[0]){
                    case "out_time_us":seconds=Parse(kv[1])/1e6;break;
                    case "fps":fps=kv[1];break;
                    case "speed":speed=kv[1].Trim();break;
                    case "progress":
                        events?.Live?.Invoke(f.FullName,$"{Math.Clamp((seconds+offset)/v.Duration,0,1):P1}  {fps} FPS  {speed}");break;
                }
            }
        });
        try{while(!p.WaitForExit(1000))Space(0);}
        catch{if(!p.HasExited)p.Kill(true);p.WaitForExit();throw;}
        pump.GetAwaiter().GetResult();token.ThrowIfCancellationRequested();
        if(p.ExitCode!=0)throw new IOException(string.Join(" ",err.Result.Split('\n',StringSplitOptions.RemoveEmptyEntries).TakeLast(6)));
    }
    record Timeline(long Frames,double Fps,double Start,double Duration,double[] Audio);
    Timeline TimelineOf(string path){
        var data=JsonNode.Parse(Run("ffprobe",["-v","error","-protocol_whitelist","file","-count_packets","-show_streams","-of","json",path]));
        var streams=data["streams"].AsArray();
        var v=streams.First(x=>x["codec_type"].ToString()=="video");
        var fps=v["avg_frame_rate"].ToString().Split('/');
        double rate=fps.Length==2&&Parse(fps[1])>0?Parse(fps[0])/Parse(fps[1]):0;
        return new((long)Parse(v["nb_read_packets"]?.ToString()),rate,Parse(v["start_time"]?.ToString()),Parse(v["duration"]?.ToString()),
            streams.Where(x=>x["codec_type"]?.ToString()=="audio").Select(x=>Parse(x["start_time"]?.ToString())).ToArray());
    }
    long[] Detect(FileInfo f,Video v,string temp){
        var timeline=TimelineOf(f.FullName);
        if(timeline.Frames<1||Math.Abs(timeline.Start)>.005||Math.Abs(timeline.Fps-v.Fps)>.001||
            Math.Abs(timeline.Duration*v.Fps-timeline.Frames)>1)return [];
        string info=Run("ffmpeg",["-nostdin","-v","info","-nostats","-xerror","-protocol_whitelist","file","-i",f.FullName,"-map","0:v:0",
            "-vf","scale=320:-2,scdet=threshold=4,metadata=print:key=lavfi.scd.score:file=cuts.txt,blackdetect=d=0.25:pix_th=0.10,vfrdet","-fps_mode","passthrough","-f","null","-"],true,temp);
        if(!info.Contains("VFR:0.000000"))return [];
        var scores=File.ReadLines(Path.Combine(temp,"cuts.txt")).Where(x=>x.StartsWith("lavfi.scd.score=")).Select(x=>Parse(x.Split('=')[1])).ToArray();
        if(Math.Abs(scores.Length-timeline.Frames)>1)return [];
        SortedSet<long> transitions=[];
        for(int i=2;i<scores.Length-2;i++){
            if(scores[i]<4)continue;
            double nearby=(scores[i-2]+scores[i-1]+scores[i+1]+scores[i+2])/4;
            if(scores[i]>=Math.Max(4,nearby*3))transitions.Add(i);
        }
        foreach(Match m in Regex.Matches(info,@"black_start:([\d.]+)\s+black_end:([\d.]+)"))
            transitions.Add((long)Math.Round((Parse(m.Groups[1].Value)+Parse(m.Groups[2].Value))*v.Fps/2));
        List<long> cuts=[0];
        foreach(long frame in transitions.Append(timeline.Frames)){
            if(frame!=timeline.Frames&&(frame-cuts[^1]<v.Fps*4||timeline.Frames-frame<v.Fps*4))continue;
            long from=cuts[^1];int chunks=Math.Max(1,(int)Math.Ceiling((frame-from)/(90*v.Fps)));
            for(int j=1;j<=chunks;j++)cuts.Add(from+(frame-from)*j/chunks);
        }
        return cuts.ToArray();
    }
    record Segment(string Hash,int Q,long Frames);
    string MakeScenes(FileInfo f,Video v,string temp,Thresholds limits,ref Decision d){
        events?.Live?.Invoke(f.FullName,"场景检测");
        var cuts=Remember("adaptive-cuts",Identity(f),()=>Detect(f,v,temp));
        if(cuts.Length<3){
            log("无可用切点或非恒定帧率，使用整片编码");
            d=d with{Trace=d.Trace+"\n场景模式回退到整片编码（无有效切点或时间轴不适用）"};return null;
        }
        string stamp=HashName(JsonSerializer.Serialize(new{d.Key,d.Mode,d.Cq,d.Codec,cuts}));
        var directory=Directory.CreateDirectory(Path.Combine(dest,".vc-resume-"+stamp)).FullName;
        if(File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))throw new IOException("无效的分段缓存路径");
        current.Value.Parts=directory;
        current.Value.Edges.AddRange(cuts.Skip(1).SkipLast(1).Select(n=>n/v.Fps));
        var files=new StringBuilder();var notes=new List<string>();
        int previous=0;var actual=new List<int>();
        string Digest(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
        for(int i=0;i<cuts.Length-1;i++){
            Check();
            long frames=cuts[i+1]-cuts[i];
            double start=cuts[i]/v.Fps,duration=frames/v.Fps,len=Math.Min(5,duration*.8);
            notes.Add($"场景 {i+1}/{cuts.Length-1}   起点 {start:F2}s   {frames} 帧");
            string name=$"scene{i:D6}.mp4",file=Path.Combine(directory,name),manifest=Path.ChangeExtension(file,"json");
            Segment done=null;
            if(File.Exists(file)&&File.Exists(manifest)){
                try{done=JsonSerializer.Deserialize<Segment>(File.ReadAllText(manifest));}
                catch(JsonException){}
            }
            if(done!=null&&done.Frames==frames&&Digest(file)==done.Hash){
                previous=done.Q;
                notes.Add($"已恢复 CQ {previous}");log($"复用第 {i+1} 段，校验一致");
            }else{
                double[] samples=duration<15?[start+(duration-len)/2]:[start+.12*(duration-len),start+.5*(duration-len),start+.88*(duration-len)];
                var point=Search(f,v,temp,d.Codec,d.Mode,samples,len,limits,notes,d.Cq);
                if(point==null)throw new InvalidDataException($"场景 {i+1} 未达到画质门槛，停止生成该副本");
                int q=previous==0?point.Q:Math.Min(point.Q,previous+4);
                if(d.Final!=null)q=Math.Min(q,d.Cq);
                if(q!=point.Q&&TestPoint(f,v,temp,d.Codec,d.Mode,q,samples,len,limits,notes).Margin<0)q=point.Q;
                previous=q;
                log($"场景 {i+1}/{cuts.Length-1}   CQ {q}");
                string partialFile=Path.Combine(temp,name);
                EncodeFile(f,v,["-protocol_whitelist","file","-ss",Num(Math.Max(0,start-.1/v.Fps)),"-i",f.FullName,
                    "-map","0:v:0","-frames:v",frames.ToString(),"-map_metadata","-1","-map_chapters","-1",..Encode(d.Codec,q,d.Mode),partialFile],start);
                if(TimelineOf(partialFile).Frames!=frames)throw new InvalidDataException("分段帧数不符，未发布副本");
                string partialMeta=Path.Combine(temp,"checkpoint.json");
                File.WriteAllText(partialMeta,JsonSerializer.Serialize(new Segment(Digest(partialFile),q,frames)));
                File.Move(partialFile,file,true);File.Move(partialMeta,manifest,true);
                notes.Add($"实际编码 CQ {q}");
            }
            actual.Add(previous);
            files.AppendLine("file "+name);
            files.AppendLine("duration "+Num(duration));
        }
        string list=Path.Combine(directory,"parts.ffconcat");
        File.WriteAllText(list,files.ToString(),new UTF8Encoding(false));
        d=d with{SceneQ=actual.Min()==actual.Max()?actual.Min().ToString():$"{actual.Min()}～{actual.Max()}",Cuts=cuts.Length-1,Trace=d.Trace+"\n"+string.Join("\n",notes),Description=d.Final!=null?d.Description:d.Description+$"   分场景 {cuts.Length-1} 段"};
        return list;
    }
    void JoinScenes(FileInfo f,Video v,string list,string[] flags,string part){
        Check();
        FF(["-protocol_whitelist","file","-f","concat","-safe","1","-i",list,"-protocol_whitelist","file","-i",f.FullName,
            "-map","0:v:0","-map","1:a?","-map","1:s?","-map","1:t?","-map_metadata","1","-map_chapters","1","-c","copy",..v.AudioArgs,..flags,part]);
    }
    void VerifyScenes(string original,string part,Video v){
        var a=TimelineOf(original);var b=TimelineOf(part);
        if(a.Frames!=b.Frames||a.Audio.Length!=b.Audio.Length||Math.Abs(a.Start-b.Start)>.05||
           (b.Duration>0&&Math.Abs(a.Duration-b.Duration)>Math.Max(.05,1/v.Fps))||
           a.Audio.Zip(b.Audio).Any(x=>Math.Abs((x.First-a.Start)-(x.Second-b.Start))>.08))
            throw new InvalidDataException("分段合并帧数或音视频时间轴偏差过大，未发布副本");
    }
}
