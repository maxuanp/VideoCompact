using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Globalization;

partial class Engine{
    volatile string cudaTool;
    void PrepareBackend(){
        cudaTool=null;
        if(cfg.Cuda){
            foreach(var exe in new[]{Path.Combine(AppContext.BaseDirectory,"cuda","ffmpeg.exe"),Path.Combine(tools,"ffmpeg.exe")}){
                if(!File.Exists(exe))continue;
                try{
                    if(!Run(exe,["-hide_banner","-filters"]).Contains("libvmaf_cuda"))continue;
                    Run(exe,["-v","error","-f","lavfi","-i","testsrc2=s=640x360:d=0.25","-filter_complex",
                        "split[a][b];[a]hwupload_cuda[x];[b]hwupload_cuda[y];[x][y]libvmaf_cuda=feature=name=float_ssim","-f","null","-"]);
                    cudaTool=exe;break;
                }catch(IOException e){log("CUDA 评分检测失败 "+e.Message);}
            }
        }
        log(cudaTool!=null?"试压评分使用 CUDA，成品采用 CPU 独立复核":cfg.Cuda?"未找到兼容的 libvmaf_cuda，使用 CPU 评分和 NVENC 编码":"CPU 评分，NVENC 编码");
    }
    record ScoreData(double Mean,double Ssim,double P5,double Band,double X);
    ScoreData ComparePair(string[] inputs,Video v,string work,double len,bool audit){
        string file=Path.Combine(work,"scores.json"),xfile=Path.Combine(work,"xps.txt");
        string Filters(bool gpu){
            string prep="format=yuv420p,settb=1/30,setpts=N"+(gpu?",hwupload_cuda":"");
            string core=$"[0:v:0]{prep}[a];[1:v:0]{prep}[b];";
            string metric=(gpu?"libvmaf_cuda":"libvmaf")+
                "=shortest=1:n_threads=4:model=version="+Model(v)+":feature=name=float_ssim"+
                (audit?@"|name=cambi\\:full_ref=true":"")+":log_fmt=json:log_path=scores.json";
            return audit?core+"[a]split[a1][a2];[b]split[b1][b2];[a1][b1]"+metric+"[vm];[a2][b2]xpsnr=shortest=1:stats_file=xps.txt[xp]":core+"[a][b]"+metric;
        }
        while(true){
            string cuda=audit?null:cudaTool;
            try{
                string[] output=audit?["-map","[vm]","-map","[xp]"]:[];
                Run(cuda??"ffmpeg",["-nostdin","-v","error","-xerror",..inputs,"-filter_complex",Filters(cuda!=null),
                    ..output,"-enc_time_base:v","filter","-fps_mode:v","passthrough","-an","-sn","-f","null","-"],false,work);
                var data=JsonNode.Parse(File.ReadAllText(file));
                var values=data["frames"].AsArray().Select(x=>x["metrics"]["vmaf"].GetValue<double>()).Order().ToArray();
                if(values.Length<Math.Max(2,len*v.Fps*.9))throw new InvalidDataException("画质对比帧数不足");
                var pooled=data["pooled_metrics"];
                double mean=pooled["vmaf"]["mean"].GetValue<double>(),ssim=pooled["float_ssim"]["mean"].GetValue<double>();
                if(!double.IsFinite(mean+ssim)||values.Any(x=>!double.IsFinite(x)))throw new InvalidDataException("评分异常");
                double band=0,x=0;
                if(audit){
                    band=pooled["cambi_full_reference"]["mean"].GetValue<double>();
                    var match=Regex.Match(File.ReadAllText(xfile),@"XPSNR average.*?y:\s*([0-9.]+|inf)",RegexOptions.IgnoreCase);
                    if(!match.Success)throw new InvalidDataException("未获取 XPSNR 评分");
                    x=match.Groups[1].Value.ToLowerInvariant()=="inf"?999:Parse(match.Groups[1].Value);
                }
                return new(mean,ssim,values[(values.Length-1)/20],band,x);
            }catch(Exception e)when(cuda!=null&&e is not OperationCanceledException){
                cudaTool=null;log("CUDA 评分不可用，已自动切换到 CPU。"+e.Message);
            }finally{File.Delete(file);File.Delete(xfile);}
        }
    }
    Audit AuditResult(FileInfo f,string part,string temp,Video v,Decision d,Thresholds limits){
        double mean=100,p5=100,ssim=1,band=0,x=999;
        List<string> notes=[$"成品独立抽检  CQ {d.SceneQ??d.Cq.ToString()}  {(d.Mode>=10?10:8)} bit"];
        double len=Math.Min(4,v.Duration/8);
        var starts=Enumerable.Range(0,3).Select(i=>{
            var choices=Enumerable.Range(1,7).Select(j=>(i+j/8d)*v.Duration/3-len/2).Where(t=>t>=0&&t+len<=v.Duration);
            return choices.OrderByDescending(t=>d.Starts.Min(s=>Math.Abs(s-t))).First();
        }).ToList();
        if(d.Cuts>0)starts.AddRange(current.Value.Edges.Take(3).Select(t=>Math.Clamp(t-len/2,0,v.Duration-len)));
        foreach(double t in starts.Distinct()){
            Check();events?.Live?.Invoke(f.FullName,$"复核 {t:F1}s");
            string[] Read(string path)=>["-protocol_whitelist","file","-ss",Num(t),"-t",Num(len),"-i",path];
            var m=ComparePair([..Read(part),..Read(f.FullName)],v,temp,len,true);
            mean=Math.Min(mean,m.Mean);p5=Math.Min(p5,m.P5);ssim=Math.Min(ssim,m.Ssim);
            band=Math.Max(band,m.Band);x=Math.Min(x,m.X);
            notes.Add($"{t:F2}s  VMAF {m.Mean:F2}   P5 {m.P5:F2}   SSIM {m.Ssim:F4}   CAMBI Δ {m.Band:F3}   XPSNR-Y {DbText(m.X)}");
        }
        bool ok=mean>=limits.Vmaf&&p5>=opt.P5&&ssim>=limits.Ssim;
        if(band>1||x<35)notes.Add("提示：色带变化或亮度失真较大，请重点目视复核。");
        notes.Add(ok?"成品抽检通过":"成品抽检未通过，未发布此版本");
        return new(mean,p5,ssim,band,x,"CPU",ok,string.Join(Environment.NewLine,notes));
    }
    internal static string DbText(double n)=>n>=999?"∞":$"{n:F2} dB";
}
