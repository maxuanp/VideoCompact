using System.Diagnostics;
using System.Text.Json;

partial class MainWindow {
    int found;
    string eta="";
    readonly Dictionary<string,Thresholds> overrides=new(StringComparer.OrdinalIgnoreCase);
    readonly ComboBox preset=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly NumericUpDown ssim=new(){Minimum=.900m,Maximum=1m,Increment=.001m,DecimalPlaces=3,Value=.980m};
    readonly Label summary=new(){BackColor=Color.White,ForeColor=blue,Padding=new Padding(9,0,0,0),TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
    static readonly (int Q,decimal S)[] profiles=[(98,.995m),(95,.980m),(93,.970m),(90,.950m)];
    void InitPresets(){
        Caption("画质",24,183,80);Place(preset,115,186,138);
        Caption("最低 VMAF",270,183,98);Place(quality,367,186,66);
        Caption("最低 SSIM",462,183,96);Place(ssim,558,186,100);
        Caption("至少减小 %",689,183,107);Place(saving,795,186,73);
        Caption("始终保留原片",911,184,130);
        settings.AddRange([preset,ssim]);
        preset.Items.AddRange(["极致画质","高画质","均衡压缩","容量优先","自定义"]);
        bool updating=false;
        preset.SelectedIndexChanged+=(_,_)=>{
            if(preset.SelectedIndex is >=0 and <4){
                low.Value=new[]{94,90,87,84}[preset.SelectedIndex];
                updating=true;var p=profiles[preset.SelectedIndex];quality.Value=p.Q;ssim.Value=p.S;updating=false;
            }
        };
        void Custom(object sender,EventArgs e){if(!updating)preset.SelectedIndex=4;}
        quality.ValueChanged+=Custom;ssim.ValueChanged+=Custom;
        preset.SelectedIndex=1;
    }
    static string SizeText(double bytes)=>bytes>=1e12?$"{bytes/1e12:0.00} TB":bytes>=1e9?$"{bytes/1e9:0.00} GB":bytes>=1e6?$"{bytes/1e6:0.00} MB":$"{bytes/1e3:0.0} KB";
    static string Delta(double difference,bool percent=false)=>difference==0?"不变":
        (difference>0?"节省 ":"增加 ")+(percent?$"{Math.Abs(difference):0.0}%":SizeText(Math.Abs(difference)));
    static long Forecast(Item it){
        var d=it.Choice;
        if(d?.Predicted>0)return d.Predicted;
        // Old records only store the video-track ratio.
        if(d?.Score>0&&d.Info!=null&&it.Bytes>0)
            return (long)Math.Round(it.Bytes-Math.Min(it.Bytes,d.Info.Rate*1e6*d.Info.Duration/8)*(1-d.Ratio));
        return 0;
    }
    void FormatCell(object sender,DataGridViewCellFormattingEventArgs e){
        if(e.Value is not double n||e.ColumnIndex<0)return;
        var name=grid.Columns[e.ColumnIndex].Name;
        if(name is "原片" or "预计副本" or "实际副本")e.Value=SizeText(n);
        else if(name=="XPSNR Y")e.Value=Engine.DbText(n);
        else if(name is "预计变化" or "实际变化" or "预计幅度" or "实际幅度"){
            e.Value=Delta(n,name.EndsWith("幅度"));
            e.CellStyle.ForeColor=n<0?Color.Firebrick:n>0?Color.SeaGreen:Color.Gray;
        }else return;
        e.FormattingApplied=true;
    }
    void RefreshSummary(){
        ShowSpeed();
        int count=0;long original=0,estimate=0,delta=0,actual=0;
        foreach(var it in rows.Values){
            original+=it.Bytes;actual+=it.Size;
            long bytes=Forecast(it);
            if(bytes<=0||it.Choice.Cq==0||it.State is "跳过" or "失败" or "验收未过")continue;
            count++;estimate+=bytes;delta+=it.Bytes-bytes;
        }
        string free="未知";
        try{if(Path.IsPathFullyQualified(dst.Text)&&!dst.Text.StartsWith(@"\\"))
            free=SizeText(new DriveInfo(Path.GetPathRoot(dst.Text)).AvailableFreeSpace);}catch(IOException){}catch(ArgumentException){}catch(UnauthorizedAccessException){}
        string scope=historyView?"历史":$"扫描 {found} 项";
        summary.Text=$"{scope}   ·   列表 {rows.Count} 项    原片 {SizeText(original)}     试压通过 {count} 项    预计副本 {SizeText(estimate)}    预计节省 {SizeText(delta)}\n已记录副本 {SizeText(actual)}     输出盘可用 {free}     保留原片时，生成副本会额外占用空间    {eta}";
    }
    string OverrideText(string path)=>overrides.TryGetValue(path,out var t)?$"{t.Vmaf} / {t.Ssim:F3} / {t.Save}%":"默认";
    void SetOne(Item it){
        var choice=overrides.GetValueOrDefault(it.Path)??new Thresholds((int)quality.Value,(double)ssim.Value,(int)saving.Value);
        using var form=new Form{Text="单项参数 · "+Path.GetFileName(it.Path),Font=Font,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(395,205),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        NumericUpDown Field(string title,int y,decimal value,decimal min,decimal max,int decimals=0){
            var field=new NumericUpDown{Minimum=min,Maximum=max,Value=value,DecimalPlaces=decimals,Increment=decimals==0?1:.001m};
            field.SetBounds(196,y,147,30);
            form.Controls.AddRange([new Label{Text=title,Left=20,Top=y+4,Width=170,Height=30},field]);
            return field;
        }
        var a=Field("最低 VMAF",14,choice.Vmaf,90,99);
        var b=Field("最低 SSIM",57,(decimal)choice.Ssim,.9m,1,3);
        var c=Field("至少减小 %",100,choice.Save,5,90);
        var ok=new Button{Text="应用",DialogResult=DialogResult.OK,Left=225,Top=152,Width=118,Height=36};
        form.Controls.AddRange([ok,new Button{Text="恢复全局设置",DialogResult=DialogResult.Retry,Left=20,Top=152,Width=165,Height=36}]);
        var result=form.ShowDialog(this);
        if(result==DialogResult.OK)overrides[it.Path]=new((int)a.Value,(double)b.Value,(int)c.Value);
        else if(result==DialogResult.Retry)overrides.Remove(it.Path);
        else return;
        UpdateRow(it with{Choice=null,State="参数已改",Detail="下次试压或生成时生效。已有成品不会覆盖。"});
        RefreshSummary();
    }
    async Task ShowInfo(Item item,bool trials){
        string text;
        if(trials){
            var d=item.Choice;
            text=d==null?"没有试压记录，请先试压。":d.Description+"\r\n\r\n"+d.Trace+
                "\r\n画质取样起点（秒）  "+string.Join("、",d.Starts.Select(x=>x.ToString("F1")))+
                (d.Predicted>0?$"\r\n原片 {item.Bytes/1e6:N2} MB   预计副本 {d.Predicted/1e6:N2} MB   {Delta(item.Bytes-d.Predicted)}":"");
        }else{
            var engine=new Engine(new(src.Text,dst.Text,"auto",1,95,20,false,global::Container.Auto),_=>{},(_,_,_)=>{},CancellationToken.None,new(true));
            var v=item.Info??await Task.Run(()=>engine.Probe(item.Path));
            text=$"{item.Path}\r\n\r\n文件大小   {item.Bytes/1e6:N2} MB\r\n时长   {TimeSpan.FromSeconds(v.Duration)}\r\n编码   {v.Codec}\r\n分辨率   {v.Width} × {v.Height}\r\n帧率   {v.Fps:F3} fps\r\n参考码率   {v.Rate:F3} Mbps\r\nHDR 或广色域   {(v.Hdr?"是":"否")}\r\n其他轨道   {v.Tracks}\r\n副本   {item.Target}";
        }
        if(IsDisposed)return;
        using var dialog=new Form{Text=trials?"试压详情":"视频参数",Font=Font,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(760,440)};
        dialog.Controls.Add(new RichTextBox{Text=text,ReadOnly=true,Dock=DockStyle.Fill,DetectUrls=false,BackColor=Color.White});
        dialog.ShowDialog(this);
    }
    static void OpenLocal(string path,bool folder=false){
        if(!File.Exists(path))throw new FileNotFoundException("文件不存在或已移动。");
        if(folder){Process.Start(new ProcessStartInfo("explorer.exe"){UseShellExecute=false,ArgumentList={"/select,",path}});return;}
        if(!Engine.IsMedia(path))throw new IOException("仅支持打开视频。");
        Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
    }
    void InitActions(){
        var menu=new ContextMenuStrip();
        grid.ContextMenuStrip=menu;
        grid.CellMouseDown+=(_,e)=>{
            if(e.Button==MouseButtons.Right&&e.RowIndex>=0)grid.CurrentCell=grid.Rows[e.RowIndex].Cells["文件"];
        };
        ToolStripItem Entry(string title,Func<Item,Task> handler){
            var action=menu.Items.Add(title);
            action.Click+=async(_,_)=>{
                var it=Current();if(it==null)return;
                try{await handler(it);}catch(Exception e){if(!IsDisposed)MessageBox.Show(this,e.Message);}
            };
            return action;
        }
        Entry("打开原视频",i=>{OpenLocal(i.Path);return Task.CompletedTask;});
        var open=Entry("打开压缩副本",i=>{OpenLocal(i.Target);return Task.CompletedTask;});
        Entry("打开原片所在目录",i=>{OpenLocal(i.Path,true);return Task.CompletedTask;});
        Entry("复制原片路径",i=>{Clipboard.SetText(i.Path);return Task.CompletedTask;});
        menu.Items.Add(new ToolStripSeparator());
        Entry("查看视频参数",i=>ShowInfo(i,false));
        Entry("查看试压详情",i=>ShowInfo(i,true));
        var edit=Entry("单独调整压缩参数",i=>{SetOne(i);return Task.CompletedTask;});
        var retry=Entry("仅重新试压此文件（忽略缓存）",i=>Execute(1,i.Path));
        menu.Opening+=(_,e)=>{
            var i=Current();e.Cancel=i==null||cancel!=null||grid.PointToClient(Cursor.Position).Y<grid.ColumnHeadersHeight;
            open.Enabled=i?.Target?.Length>0;
            edit.Enabled=retry.Enabled=!historyView;
        };
    }
}

