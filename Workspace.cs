using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

partial class MainWindow{
    readonly ComboBox bits=new(){DropDownStyle=ComboBoxStyle.DropDownList},strategy=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly TextBox cacheDir=new(){PlaceholderText="留空使用 Windows 临时目录，建议选择本地 SSD"};
    readonly NumericUpDown cacheLimit=new(){Maximum=500,Value=12};
    readonly CheckBox quick=new(){Text="快速初筛",Checked=true},cuda=new(){Text="优先 CUDA 评分",Checked=true},
        disks=new(){Text="磁盘调度和预读",Checked=true},retry=new(){Text="成品未达标重试一次",Checked=true},
        awake=new(){Text="运行时防休眠",Checked=true},tray=new(){Text="最小化到托盘",Checked=true};
    readonly RichTextBox inspector=new(){Dock=DockStyle.Fill,BackColor=Color.White,BorderStyle=BorderStyle.None,ReadOnly=true,DetectUrls=false};
    readonly SplitContainer split=new(){Dock=DockStyle.Fill,FixedPanel=FixedPanel.Panel2,SplitterWidth=6};
    readonly CheckedListBox columns=new(){CheckOnClick=true,IntegralHeight=false};
    readonly NotifyIcon icon=new(){Icon=SystemIcons.Application,Text="视频压缩助手 5.0"};
    readonly NumericUpDown minMB=Number(),maxMB=Number(),gain=Number(),minScore=Number(100);
    readonly HashSet<string> basic=["选","文件","状态","实时进度","原片","预计副本","预计变化","VMAF","实际副本","成品分"];
    bool arranging;
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    static NumericUpDown Number(int max=10000000)=>new(){Maximum=max};
    Advanced CurrentAdvanced()=>new(bits.SelectedIndex,strategy.SelectedIndex,quick.Checked,cuda.Checked,cacheDir.Text.Trim(),
        (int)cacheLimit.Value,disks.Checked,retry.Checked,awake.Checked,tray.Checked,decode.Checked);
    void AdvancedSettings(Advanced a){
        if(a==null)return;
        decode.Checked=a.HardwareDecode;bits.SelectedIndex=a.Depth;strategy.SelectedIndex=a.Strategy;quick.Checked=a.Fast;cuda.Checked=a.Cuda;
        cacheDir.Text=a.Cache;cacheLimit.Value=a.CacheGB;disks.Checked=a.Disk;retry.Checked=a.Retry;awake.Checked=a.Sleep;tray.Checked=a.Tray;
    }
    void InitWorkspace(){
        split.Size=new Size(1000,215);split.SplitterDistance=739;split.Panel1MinSize=260;split.Panel2MinSize=170;
        split.Panel2.Padding=new Padding(10,7,8,4);split.Panel2.BackColor=Color.White;
        split.Panel1.Controls.Add(grid);split.Panel2.Controls.Add(inspector);
        inspector.Text="选择视频查看试压、成品复核与容量明细。\n\n支持拖入文件和文件夹。";
        AddTab("任务列表",split);
        grid.CellPainting+=PaintProgress;
        AllowDrop=true;
        DragEnter+=(_,e)=>e.Effect=cancel==null&&e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;
        DragDrop+=async(_,e)=>{if(cancel==null&&e.Data.GetData(DataFormats.FileDrop) is string[] files)await Import(files);};
        var menu=new ContextMenuStrip();
        void ShowWindow(){Show();WindowState=FormWindowState.Normal;Activate();icon.Visible=false;}
        menu.Items.Add("显示窗口",null,(_,_)=>ShowWindow());
        menu.Items.Add("退出",null,(_,_)=>Close());
        icon.ContextMenuStrip=menu;icon.DoubleClick+=(_,_)=>ShowWindow();
        Resize+=(_,_)=>{if(tray.Checked&&WindowState==FormWindowState.Minimized){icon.Visible=true;Hide();}};
        FormClosed+=(_,_)=>{icon.Visible=false;icon.Dispose();SetThreadExecutionState(0x80000000);};
    }
    void InitExtra(){
        Panel panel=new(){AutoScroll=true};
        AddTab("筛选与列",panel);
        void Put(Control c,int x,int y,int w,int h=30,bool disable=true){
            c.SetBounds(x,y,w,h);panel.Controls.Add(c);if(disable)settings.Add(c);
        }
        void LabelAt(string text,int x,int y,int w)=>Put(new Label{Text=text,TextAlign=ContentAlignment.MiddleLeft},x,y,w,32,false);
        void ButtonAt(string title,int x,int y,int w,Action click){
            var b=new Button{Text=title,BackColor=Color.White,ForeColor=blue,FlatStyle=FlatStyle.Flat};
            b.Click+=(_,_)=>click();Put(b,x,y,w,35);
        }
        LabelAt("原片 MB",12,12,84);Put(minMB,100,12,105);LabelAt("至",211,12,30);Put(maxMB,245,12,104);
        LabelAt("最低节省 MB",12,56,113);Put(gain,132,57,112);LabelAt("最低 VMAF",266,56,103);Put(minScore,374,57,81);
        ButtonAt("应用筛选",12,99,116,()=>{ApplyFilter();tabs.SelectedIndex=0;});
        ButtonAt("清除筛选",138,99,116,()=>{ClearFilters();tabs.SelectedIndex=0;});
        ButtonAt("仅选试压通过",265,99,145,()=>Pick(true));
        ButtonAt("仅选达节省值",422,99,146,()=>Pick(false));
        LabelAt("0 表示不限。仅选操作会取消隐藏行的勾选。",12,145,534);
        ButtonAt("精简列",12,187,105,()=>SetVisible(basic));
        ButtonAt("全部列",130,187,105,()=>SetVisible(null));
        ButtonAt("显示或隐藏详情",247,187,179,()=>split.Panel2Collapsed=!split.Panel2Collapsed);
        Put(columns,600,9,345,215,false);
        columns.ItemCheck+=(_,e)=>{
            if(arranging)return;
            string name=columns.Items[e.Index].ToString();
            if(name is "文件" or "选"){e.NewValue=CheckState.Checked;return;}
            grid.Columns[name].Visible=e.NewValue==CheckState.Checked;
        };
        panel=new Panel{AutoScroll=true};AddTab("编码与缓存",panel);
        bits.Items.AddRange(["8bit","10bit","8 / 10bit 择优"]);bits.SelectedIndex=0;
        strategy.Items.AddRange(["综合优先","画质优先","容量优先"]);strategy.SelectedIndex=0;
        LabelAt("输出位深",12,10,92);Put(bits,107,11,174);LabelAt("择优策略",311,10,90);Put(strategy,403,11,153);
        Put(quick,590,12,139);Put(cuda,736,12,211);
        LabelAt("样片缓存",12,56,94);Put(cacheDir,107,56,445);
        ButtonAt("浏览…",567,53,102,()=>{using var dlg=new FolderBrowserDialog();if(dlg.ShowDialog()==DialogResult.OK)cacheDir.Text=dlg.SelectedPath;});
        LabelAt("上限 GiB",699,55,90);Put(cacheLimit,796,55,91);
        Put(disks,12,104,190);Put(retry,210,104,219);Put(awake,444,104,170);Put(tray,641,104,176);
        LabelAt("缓存上限设为 0 可禁用。10bit 需要播放器支持，HDR 和高位深原片仍会跳过。",12,148,935);
        LabelAt("AV1 搜索 CQ 14～48，H.265 搜索 CQ 14～38。成品将独立抽检，CAMBI 和 XPSNR 仅供参考。",12,184,948);
    }
    void SetVisible(IEnumerable<string> names){
        arranging=true;columns.Items.Clear();
        foreach(DataGridViewColumn col in grid.Columns){
            if(col.Name=="路径")continue;
            col.Visible=names==null||names.Contains(col.Name)||col.Name is "文件" or "选";
            columns.Items.Add(col.Name,col.Visible);
        }
        arranging=false;
    }
    void PaintProgress(object sender,DataGridViewCellPaintingEventArgs e){
        if(e.RowIndex<0||e.ColumnIndex<0||grid.Columns[e.ColumnIndex].Name!="实时进度")return;
        var bounds=e.CellBounds;
        e.PaintBackground(bounds,true);
        var state=grid.Rows[e.RowIndex].Cells["状态"].Value?.ToString();
        string s=e.Value?.ToString()??"";
        var match=Regex.Match(s,@"(\d+[.,]?\d*)\s*%");
        double pct=state is "已生成" or "已验证" or "试压通过"?100:0;
        if(match.Success&&double.TryParse(match.Groups[1].Value,out var n))pct=n;
        if(pct>0){
            using var brush=new SolidBrush(Color.FromArgb(182,228,210));
            e.Graphics.FillRectangle(brush,bounds.Left+1,bounds.Top+2,(int)((bounds.Width-3)*Math.Min(100,pct)/100),bounds.Height-4);
        }
        if(s==""&&pct==100)s="100%";
        TextRenderer.DrawText(e.Graphics,s,grid.Font,bounds,pct>0?Color.FromArgb(22,65,72):e.CellStyle.ForeColor,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
        e.Handled=true;
    }
    void ApplyFilter(){
        string q=string.Concat(search.Text.Select(c=>c switch{'['=>"[[]",']'=>"[]]",'*'=>"[*]",'%'=>"[%]",'\''=>"''",_=>c.ToString()}));
        var terms=new List<string>();
        if(q!="")terms.Add("("+string.Join(" OR ",new[]{"文件","原因","分辨率","状态","源编码","择优","单项设置"}.Select(c=>$"[{c}] LIKE '%{q}%'"))+")");
        if(minMB.Value>0)terms.Add($"[原片]>={minMB.Value*1000000}");
        if(maxMB.Value>0)terms.Add($"[原片]<={maxMB.Value*1000000}");
        if(gain.Value>0)terms.Add($"[预计变化]>={gain.Value*1000000}");
        if(minScore.Value>0)terms.Add($"[VMAF]>={minScore.Value}");
        string state=scopeFilter.SelectedIndex switch{
            1=>"[状态] NOT IN ('已验证','已生成','跳过','试压通过')",2=>"[状态]='试压通过'",3=>"[状态] IN ('已验证','已生成')",
            4=>"[状态] IN ('失败','待复核','副本异常','原片已变化','验收未过')",5=>"[状态]='跳过'",6=>"[选]=true",_=>""
        };
        if(state.Length>0)terms.Add(state);
        selectionDirty=true;
        table.DefaultView.RowFilter=string.Join(" AND ",terms);
    }
    void ClearFilters(){scopeFilter.SelectedIndex=0;minMB.Value=maxMB.Value=gain.Value=minScore.Value=0;search.Clear();ApplyFilter();}
    void Pick(bool passed){
        if(historyView)return;
        ApplyFilter();
        var visible=table.DefaultView.Cast<DataRowView>().Select(r=>r.Row).ToHashSet();
        BatchSelection((row,_)=>visible.Contains(row)&&(passed?(string)row["状态"]=="试压通过":row["预计变化"] is double n&&n>0&&n>=1e6*(double)gain.Value));
        tabs.SelectedIndex=0;
    }
    void InspectItem(Item it){
        var d=it.Choice;var a=d?.Final;
        var lines=new List<string>{Path.GetFileName(it.Path),"",it.State+"    "+SizeText(it.Bytes)};
        if(it.Info is Video v)lines.Add($"{v.Codec}   {v.Width} × {v.Height}\n{v.Fps:F2} fps    {v.Rate:F2} Mbps");
        if(d?.Predicted>0){
            lines.Add($"\n试压   {d.Codec.Split('_')[0]}   CQ {d.BestQ}\n{Engine.ModeName(d.Mode)}\n预计 {SizeText(d.Predicted)}   {Delta(it.Bytes-d.Predicted)}\nVMAF {d.Score:F2}   P5 {d.LowScore:F2}\nSSIM {d.Ssim:F4}");
            if(a!=null)lines.Add($"\n成品抽检   {(a.Passed?"达标":"未达标")}   CQ {d.SceneQ??d.Cq.ToString()}\nVMAF {a.Mean:F2}   P5 {a.P5:F2}\nSSIM {a.Ssim:F4}\nCAMBI Δ {a.Cambi:F2}\nXPSNR-Y {Engine.DbText(a.Xpsnr)}");
        }
        if(a?.WorstSecond>0)lines.Add($"\n最差一秒  {a.WorstSecond:F2}   {TimeSpan.FromSeconds(a.WorstTime):hh\\:mm\\:ss}\n低于目标帧占比  {a.LowPercent:F1}%");
        if(it.Size>0)lines.Add($"\n副本 {SizeText(it.Size)}   {Delta(it.Bytes-it.Size)}");
        if(a!=null&&a.Notes.Contains("提示"))lines.Add("注意色带和亮度失真，建议目视复核。");
        if(it.Detail!="")lines.Add("\n"+it.Detail);
        inspector.Text=string.Join(Environment.NewLine,lines);
    }
    async Task Import(string[] paths){
        if(cancel!=null||paths.Length==0)return;
        try{
            var entries=paths.Select(Path.GetFullPath).ToArray();
            var common=Directory.Exists(entries[0])?entries[0]:Path.GetDirectoryName(entries[0]);
            while(!entries.All(x=>x.Equals(common,StringComparison.OrdinalIgnoreCase)||x.StartsWith(Path.EndsInDirectorySeparator(common)?common:common+@"\",StringComparison.OrdinalIgnoreCase))){
                common=Path.GetDirectoryName(common);
                if(common==null)throw new IOException("一次请拖入同一个盘符下的文件或文件夹。");
            }
            using var source=new CancellationTokenSource();cancel=source;stop.Enabled=true;
            settings.ForEach(c=>c.Enabled=false);status.Text="正在导入…";
            var list=await Task.Run(()=>{
                var result=new Dictionary<string,FileInfo>(StringComparer.OrdinalIgnoreCase);
                foreach(string input in entries){
                    var opts=new EnumerationOptions{IgnoreInaccessible=true,RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint};
                    IEnumerable<FileInfo> files=Directory.Exists(input)?new DirectoryInfo(input).EnumerateFiles("*",opts):[new FileInfo(input)];
                    foreach(var f in files){
                        source.Token.ThrowIfCancellationRequested();
                        if(f.Exists&&f.Length>0&&Engine.IsMedia(f.FullName))result[f.FullName]=f;
                    }
                }
                return result.Values.OrderByDescending(f=>f.Length).ToArray();
            });
            if(list.Length==0)throw new IOException("没有找到支持的视频。");
            src.Text=common;ResetList();ClearFilters();scanned=common;found=list.Length;
            await FillList(list.Select(f=>new Item(f.FullName,f.Length)),source.Token);
            grid.ReadOnly=false;foreach(DataGridViewColumn c in grid.Columns)c.ReadOnly=c.Index!=0;
            tabs.SelectedIndex=0;status.Text=$"拖入 {found} 个视频，已全部勾选，直接点击仅试压即可。";
        }catch(Exception ex){status.Text="导入停止  "+ex.Message;}
        finally{cancel=null;stop.Enabled=false;settings.ForEach(c=>c.Enabled=true);if(closing)Close();}
    }
}
