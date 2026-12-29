using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Globalization;

static class Resources {
    [StructLayout(LayoutKind.Sequential)]struct Last{public uint size,time;}
    [DllImport("user32.dll")]static extern bool GetLastInputInfo(ref Last data);
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr h,out Rectangle rect);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    public static bool Idle(int minutes){
        Last d=new(){size=8};
        return GetLastInputInfo(ref d)&&unchecked((uint)Environment.TickCount-d.time)>=minutes*60000;
    }
    public static bool Game(string names){
        var h=GetForegroundWindow();
        if(h==IntPtr.Zero)return false;
        GetWindowThreadProcessId(h,out var pid);
        if(pid==Environment.ProcessId||pid<=0)return false;
        try{
            using var p=Process.GetProcessById(pid);
            if(names.Split([',','，',';'],StringSplitOptions.RemoveEmptyEntries).Any(n=>Path.GetFileNameWithoutExtension(n.Trim()).Equals(p.ProcessName,StringComparison.OrdinalIgnoreCase)))return true;
            if(p.ProcessName is "explorer" or "ShellExperienceHost" or "SearchHost")return false;
            var screen=Screen.FromHandle(h).Bounds;
            // GetWindowRect returns left, top, right and bottom.
            return GetWindowRect(h,out var r)&&r.X<=screen.Left&&r.Y<=screen.Top&&r.Width>=screen.Right&&r.Height>=screen.Bottom;
        }catch{return false;}
    }
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    static long lastIdle,lastTotal;
    static double CpuLoad(){
        if(!GetSystemTimes(out long idle,out long kernel,out long user))return 0;
        long now=kernel+user,span=now-lastTotal;
        double result=lastTotal!=0&&span>0?100*(1-(idle-lastIdle)/(double)span):0;
        lastIdle=idle;lastTotal=now;return Math.Clamp(result,0,100);
    }
    public static async Task<(string Text,bool Extra)> Load(){
        using var p=Process.Start(new ProcessStartInfo("nvidia-smi.exe","-i 0 --query-gpu=utilization.encoder,utilization.gpu,temperature.gpu,power.draw,memory.used,memory.total,utilization.decoder --format=csv,noheader,nounits"){
            CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true});
        var line=p.StandardOutput.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(4500);
        try{await p.WaitForExitAsync(timeout.Token);}catch{if(!p.HasExited)p.Kill();throw;}
        var fields=(await line).Trim().Split(',');
        var a=fields.Take(6).Select(s=>double.Parse(s,CultureInfo.InvariantCulture)).ToArray();
        double cpu=CpuLoad();
        double.TryParse(fields.Last(),NumberStyles.Float,CultureInfo.InvariantCulture,out double decoder);
        return ($"CPU {cpu:F0}%   NVENC {a[0]}%   NVDEC {decoder:F0}%   GPU {a[1]}%   {a[2]:F0} °C   {a[3]:F0} W   显存 {a[4]:F0}/{a[5]:F0} MiB",cpu<85&&decoder<85&&a[0]<80&&a[1]<80&&a[2]<78&&a[5]-a[4]>2500);
    }
}

class Compare:Form{
    readonly Item item;
    NumericUpDown offset=new(){Width=92,DecimalPlaces=1};
    ComboBox zoom=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=90},pos=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=100};
    Button play=new(){Text="播放 12 秒",AutoSize=true};
    CancellationTokenSource cts;
    public Compare(Item entry){
        item=entry;Text="同步对比";Font=new Font("Microsoft YaHei UI",10);ClientSize=new(540,122);
        StartPosition=FormStartPosition.CenterParent;FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;
        offset.Maximum=(decimal)Math.Max(0,entry.Info.Duration-1);offset.Value=entry.Choice?.Final is {WorstSecond:>0} audit?Math.Clamp((decimal)audit.WorstTime-3,0,offset.Maximum):offset.Maximum/2;
        zoom.Items.AddRange(["全画面","2 倍","4 倍"]);zoom.SelectedIndex=0;
        pos.Items.AddRange(["中心","左上","中上","右上","左中","右中","左下","中下","右下"]);pos.SelectedIndex=0;
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12)};
        panel.Controls.AddRange([new Label{Text="起点（秒）",AutoSize=true},offset,zoom,pos,play,
            new Label{Text="左侧为原片，右侧为副本。空格暂停，S 逐帧，Esc 退出。",Width=510,Height=48,Padding=new Padding(0,10,0,0)}]);
        Controls.Add(panel);FormClosing+=(_,_)=>cts?.Cancel();
        play.Click+=async(_,_)=>{
            play.Enabled=false;cts=new();
            try{await StreamPair(item,offset.Value.ToString(CultureInfo.InvariantCulture),1<<zoom.SelectedIndex,pos.SelectedIndex,cts.Token);}
            catch(Exception ex){if(!cts.IsCancellationRequested)MessageBox.Show(this,ex.Message);}
            finally{cts.Dispose();cts=null;if(!IsDisposed)play.Enabled=true;}
        };
    }
    internal static string Filter(int scale,int pos){
        int j=new[]{4,0,1,2,3,5,6,7,8}[pos];
        var crop=$"crop=trunc(iw/{scale}/2)*2:trunc(ih/{scale}/2)*2:(iw-ow)*{j%3}/2:(ih-oh)*{j/3}/2";
        string pipe="setpts=PTS-STARTPTS,"+crop+",scale=700:700:force_original_aspect_ratio=decrease:force_divisible_by=2,pad=700:700:(ow-iw)/2:(oh-ih)/2,setsar=1";
        return $"[0:v:0]{pipe}[a];[1:v:0]{pipe}[b];[a][b]hstack=shortest=1";
    }
    static async Task StreamPair(Item item,string time,int scale,int pos,CancellationToken ct){
        Process Open(string tool,string[] args,bool input){
            var si=new ProcessStartInfo(Path.Combine(Engine.tools,tool+".exe")){CreateNoWindow=true,UseShellExecute=false,RedirectStandardInput=input,RedirectStandardOutput=!input};
            foreach(var s in args)si.ArgumentList.Add(s);
            return Process.Start(si);
        }
        using var player=Open("ffplay",["-v","error","-autoexit","-window_title","左 · 原片      |      右 · 副本","-i","pipe:0"],true);
        using var stop=ct.Register(()=>{try{player.Kill();}catch{}});
        using var ff=Open("ffmpeg",["-nostdin","-v","error","-protocol_whitelist","file","-ss",time,"-i",item.Path,"-protocol_whitelist","file","-ss",time,"-i",item.Target,
            "-filter_complex",Filter(scale,pos),"-t","12","-an","-sn","-c:v","rawvideo","-pix_fmt","yuv420p","-f","nut","pipe:1"],false);
        using var stopFF=ct.Register(()=>{try{ff.Kill();}catch{}});
        try{
            await ff.StandardOutput.BaseStream.CopyToAsync(player.StandardInput.BaseStream,ct);
            await ff.WaitForExitAsync(ct);
        }
        catch(IOException){if(!player.HasExited)player.Kill();return;}
        finally{player.StandardInput.Close();if(!ff.HasExited)ff.Kill();}
        await player.WaitForExitAsync(ct);
        if(player.ExitCode!=0||ff.ExitCode!=0)throw new IOException("预览启动失败，请检查 FFplay 和视频文件。");
    }
}
