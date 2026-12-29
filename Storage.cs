using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;

partial class Engine{
    readonly AsyncLocal<SampleSession> current=new();
    readonly ConcurrentDictionary<string,SemaphoreSlim> disks=new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string,byte> prefetching=new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentBag<Task> warmers=new();
    readonly object cacheLock=new();
    long reserved,busyUntil;
    static string HashName(string name)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
    sealed class Lease(SemaphoreSlim s):IDisposable{public void Dispose()=>s.Release();}
    bool DiskBusy()=>cfg.Disk&&Environment.TickCount64<Interlocked.Read(ref busyUntil);
    IDisposable LimitRead(string[] args){
        if(!cfg.Disk)return null;
        int index=Array.FindIndex(args,x=>x=="-i");
        if(index<0||index+1==args.Length||!Path.IsPathFullyQualified(args[index+1]))return null;
        if(root==null||!Under(args[index+1],root))return null;
        var drive=Path.GetPathRoot(args[index+1]);
        var gate=disks.GetOrAdd(drive,_=>new SemaphoreSlim(1));
        var start=Environment.TickCount64;
        gate.Wait(token);
        if(Environment.TickCount64-start>600)Interlocked.Exchange(ref busyUntil,Environment.TickCount64+3500);
        return new Lease(gate);
    }
    void Prefetch(FileInfo f){
        if(!IsMedia(f.FullName)||!Under(f.FullName,root)||!f.Exists||f.Attributes.HasFlag(FileAttributes.ReparsePoint)||DiskBusy()||!prefetching.TryAdd(f.FullName,0))return;
        warmers.Add(Task.Run(()=>{
            try{
                using var permit=LimitRead(["-i",f.FullName]);
                using var stream=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite,131072,FileOptions.SequentialScan);
                byte[] buf=new byte[262144];
                var watch=Stopwatch.StartNew();
                for(int i=0;i<16&&!token.IsCancellationRequested;i++)if(stream.Read(buf)==0)break;
                if(watch.ElapsedMilliseconds>350)Interlocked.Exchange(ref busyUntil,Environment.TickCount64+4000);
            }catch(IOException){}catch(UnauthorizedAccessException){}catch(OperationCanceledException){}
        }));
    }
    double Hourly(FileInfo f,Past prior){
        var old=db.Get<Past>("speed",Identity(f));
        var v=db.Get<Video>("probe",Identity(f)+"|"+opt.Audio);
        double seconds=old?.Seconds??prior?.Seconds??v?.Duration??f.Length*8/8e6;
        double bpp=v==null?.1:v.Rate*1e6/(v.Width*(double)v.Height*Math.Max(1,v.Fps));
        double gain=old?.Fraction??prior?.Fraction??(v?.Codec is "hevc" or "av1" or "vp9"?.05:Math.Clamp(bpp*1.7,.05,.65));
        return f.Length*gain/Math.Max(1,seconds);
    }
    sealed class SampleSession:IDisposable{
        readonly Engine owner;
        readonly string input,location;
        public string Parts;
        public Video Video;
        public List<double> Edges=[];
        public Stopwatch Timer=Stopwatch.StartNew();
        readonly Dictionary<string,string> local=[];
        long used;
        bool software;
        public SampleSession(Engine engine,FileInfo f){
            owner=engine;input=f.FullName;
            if(engine.cfg.CacheGB<=0)return;
            try{
                string folder=string.IsNullOrWhiteSpace(engine.cfg.Cache)?Path.GetTempPath():Path.GetFullPath(engine.cfg.Cache);
                if(folder.StartsWith(@"\\")||Under(folder,engine.root))return;
                location=Directory.CreateDirectory(Path.Combine(folder,"VideoCompact-"+Guid.NewGuid().ToString("N"))).FullName;
            }catch(Exception ex){engine.Note("缓存目录不可用 "+ex.Message);}
        }
        public string[] Read(double start,double len){
            string[] Original()=>["-protocol_whitelist","file","-ss",Num(start),"-t",Num(len),"-i",input];
            if(location==null)return Original();
            string key=Num(start)+"_"+Num(len);
            if(local.TryGetValue(key,out string found))return ["-i",found];
            long budget=checked((long)(Video.Width*(double)Video.Height*1.7*Video.Fps*len+4_000_000));
            lock(owner.cacheLock){
                if(owner.reserved+budget>owner.cfg.CacheGB*GB||new DriveInfo(Path.GetPathRoot(location)).AvailableFreeSpace<budget+5*GB)return Original();
                owner.reserved+=budget;used+=budget;
            }
            string file=Path.Combine(location,key+".mkv");
            try{
                void Cache(string[] hw)=>owner.FF([..hw,..Original(),"-map","0:v:0","-map_metadata","-1","-an","-pix_fmt","yuv420p","-c:v","ffv1","-threads","3","-fps_mode","passthrough",file]);
                if(owner.cfg.HardwareDecode&&!software){
                    try{Cache(["-hwaccel","cuda","-hwaccel_output_format","nv12","-threads","1"]);owner.Note("NVDEC 样片已解码");}
                    catch(IOException ex)when(ex is not DriveNotFoundException){
                        software=true;File.Delete(file);owner.Note("硬解不可用，改用软件解码");Cache([]);
                    }
                }else Cache([]);
                local[key]=file;return ["-i",file];
            }catch(IOException e)when(e is not DriveNotFoundException){
                owner.Note("无损缓存失败，直接读取原片。"+e.Message);File.Delete(file);return Original();
            }
        }
        public void DropParts(){
            if(Parts==null||!Directory.Exists(Parts))return;
            foreach(var file in Directory.EnumerateFiles(Parts)){
                var name=Path.GetFileName(file);
                if(System.Text.RegularExpressions.Regex.IsMatch(name,@"^scene\d{6}\.(mp4|json)$")||name=="parts.ffconcat")File.Delete(file);
            }
            if(!Directory.EnumerateFileSystemEntries(Parts).Any())Directory.Delete(Parts);
        }
        public void Dispose(){
            lock(owner.cacheLock)owner.reserved-=used;
            if(location==null)return;
            foreach(var file in Directory.EnumerateFiles(location,"*.mkv"))File.Delete(file);
            Directory.Delete(location);
        }
    }
    void Note(string msg)=>log(msg);
}
