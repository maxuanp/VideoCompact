using System.Security.Cryptography;
using System.Text.Json.Nodes;

static class Integrity{
    public static bool SamePath(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    public static bool HasProof(Item it)=>it?.Choice?.Final?.Passed==true&&it.SourceHash?.Length==64&&it.TargetHash?.Length==64&&it.TargetTicks>0&&it.SourceTicks>0;
    public static bool Counted(Item it)=>it.Size>0&&HasProof(it)&&it.State is "已生成" or "已验证";
    public static Item Inspect(Item it,bool recheck=false){
        if(it.Size<=0)return it;
        Item Invalid(string state,string reason)=>it with{State=state,Detail=reason,Choice=null,Size=0};
        if(!recheck&&it.State is "原片已变化" or "副本异常")return Invalid(it.State,it.Detail);
        if(!Engine.CopyMatches(it))return Invalid("副本异常","副本缺失、大小或修改时间有变化。");
        var src=new FileInfo(it.Path);
        if(!src.Exists||src.Length!=it.Bytes||it.SourceTicks>0&&src.LastWriteTimeUtc.Ticks!=it.SourceTicks)
            return Invalid("原片已变化","找不到原片或原片已修改，请勿替换。");
        if(!HasProof(it))return Invalid("待复核","缺少成品验收记录或原始校验值，不能确认副本来源。");
        return it with{State="已验证",Detail="已通过生成验收，大小和时间匹配。替换前可重新校验。"};
    }
    public static string Digest(string path,CancellationToken token,Action check){
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,1024*128,FileOptions.SequentialScan);
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[1024*1024];
        int n;
        while((n=stream.Read(buffer))>0){token.ThrowIfCancellationRequested();check();sha.AppendData(buffer,0,n);}
        return Convert.ToHexString(sha.GetHashAndReset());
    }
    public static bool Fits(Video source,Video result,Decision d)=>
        result.TenBit==(d.Mode>=10)&&result.Codec==d.Codec.Split('_')[0]&&source.Width==result.Width&&source.Height==result.Height&&
        source.AudioTracks==result.Tracks&&Math.Abs(source.Duration-result.Duration)<=.5&&Math.Abs(source.Fps-result.Fps)<=.1;
}
partial class Engine{
    void CheckChapters(string source,string output){
        double[][] Read(string path)=>JsonNode.Parse(Run("ffprobe",["-v","error","-protocol_whitelist","file","-show_chapters",
            "-show_entries","chapter=start_time,end_time","-of","json",path]))["chapters"].AsArray()
            .Select(c=>new[]{Parse(c["start_time"]?.ToString()),Parse(c["end_time"]?.ToString())}).ToArray();
        var a=Read(source);var b=Read(output);
        if(a.Length!=b.Length||a.Zip(b).Any(x=>Math.Abs(x.First[0]-x.Second[0])>.5||Math.Abs(x.First[1]-x.Second[1])>.5))
            throw new InvalidDataException("章节数量或时间不符");
    }
    public void VerifyCopies(List<FileInfo> files){
        if(!File.Exists(Path.Combine(opt.Output,Library.Name)))throw new IOException("请先选择包含生成记录的副本目录。");
        using var exclusive=new FileStream(Path.Combine(opt.Output,".compact.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        using var library=new Library(opt.Output);
        int finished=0;
        foreach(var f in files){
            Check();
            Item it=library.Get<Item>("history",f.FullName);
            var original=it;
            try{
                if(it==null||it.Size<=0||!Integrity.SamePath(it.Path,f.FullName)||!Path.IsPathFullyQualified(it.Target)||
                   !Under(Path.GetFullPath(it.Target),Normalize(opt.Output)))throw new InvalidDataException("没有匹配的副本记录");
                it=Integrity.Inspect(it,true);
                if(!Integrity.Counted(it))throw new InvalidDataException(it.Detail);
                using var source=new FileStream(it.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
                using var target=new FileStream(it.Target,FileMode.Open,FileAccess.Read,FileShare.Read);
                log("正在校验原片和副本  "+f.Name);
                if(Integrity.Digest(it.Path,token,Check)!=it.SourceHash){it=it with{State="原片已变化"};throw new InvalidDataException("原片哈希不匹配");}
                if(Integrity.Digest(it.Target,token,Check)!=it.TargetHash)throw new InvalidDataException("副本哈希不匹配");
                if(!Integrity.Fits(it.Choice.Info,Probe(it.Target),it.Choice))throw new InvalidDataException("编码、音轨、字幕、帧率或时长不符");
                CheckChapters(it.Path,it.Target);
                FF("-protocol_whitelist","file","-i",it.Target,"-map","0:v","-map","0:a?","-f","null","-");
                bool same=Integrity.SamePath(Path.GetFileName(it.Path),Path.GetFileName(it.Target));
                it=it with{State="已验证",Detail="双文件 SHA-256、轨道、章节、解码通过。"+(same?"同名，替换前请备份原片。":"文件名不同，不能直接覆盖。")};
                pass++;
            }catch(OperationCanceledException){throw;}
            catch(Exception e){
                fail++;
                it=(it??new(f.FullName,f.Exists?f.Length:0)) with{
                    State=it==null||it.Size<=0&&it.Target==""?"待复核":it.State is "原片已变化" or "待复核"?it.State:"副本异常",Size=0,Choice=null,Detail=e.Message};
                log(f.Name+"  "+e.Message);
            }
            if(original!=null&&Integrity.HasProof(original))
                library.Set("history",f.FullName,original with{State=it.State,Detail=it.Detail});
            events?.Row(it);progress(++finished,files.Count,0);
        }
    }
}
