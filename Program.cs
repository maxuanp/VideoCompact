using System.Data;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

static class Program {
    [STAThread]
    static int Main(string[] args){
        if(args is ["--self-test"])return Regression.Run();
        if(args.Length is 3 or 4 && args[0] is "--test" or "--hevc" or "--cancel" or "--trial" or "--scene" or "--resume-test" or "--ten" or "--verify"){
            var log=new StringBuilder();
            try{
                using var cts=new CancellationTokenSource();
                var options=new Options(args[1],args[2],args[0]=="--hevc"?"hevc_nvenc":"auto",0,95,20,args[0]!="--trial",args.Length==4?Enum.Parse<Container>(args[3]):Container.Auto,false,2,Scenes:args[0] is "--scene" or "--resume-test",Advanced:new Advanced(Depth:args[0]=="--ten"?1:0));
                var e=new Engine(options,s=>{
                    lock(log)log.AppendLine(s);
                    if(args[0]=="--resume-test"&&s.StartsWith("场景 2/"))cts.Cancel();
                    if(args[0]=="--cancel" && s.StartsWith("正在编码"))cts.CancelAfter(150);
                },(i,n,b)=>{},cts.Token,new(true));
                if(args[0]=="--verify"){e.VerifyCopies(e.Scan());log.AppendLine($"Verified {e.Completed} Failed {e.Failures}");}
                else{e.TestGpu();e.Batch();}
                return e.Failures==0?0:1;
            }catch(OperationCanceledException){log.AppendLine("已停止");return 2;
            }catch(Exception e){log.AppendLine(e.ToString());return 1;}
            finally{File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"test.log"),log.ToString());}
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainWindow());
        return 0;
    }
}
partial class MainWindow:Form {
    TextBox src=new(){PlaceholderText="选择源视频目录"},dst=new(){PlaceholderText="选择独立的副本目录"};
    ComboBox format=new(){DropDownStyle=ComboBoxStyle.DropDownList},codec=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    NumericUpDown limit=new(){Maximum=999999,Value=10},quality=new(){Minimum=90,Maximum=99,Value=95},saving=new(){Minimum=5,Maximum=90,Value=20};
    RichTextBox output=new(){ReadOnly=true,BackColor=Color.White,BorderStyle=BorderStyle.None,DetectUrls=false};
    Label status=new(){Text="就绪   ·   原片始终保留",AutoEllipsis=true};
    ProgressBar bar=new();
    Button pause,stop;
    CancellationTokenSource cancel;
    ManualResetEventSlim gate=new(true);
    bool closing;
    readonly List<Control> settings=new();
    static Color blue=Color.FromArgb(30,85,175);
    void Place(Control c,int x,int y,int w,int h=32,bool stretch=false){
        c.SetBounds(x,y,w,h);
        if(stretch)c.Anchor|=AnchorStyles.Right;
        Controls.Add(c);
    }
    void Caption(string s,int x,int y,int w)=>Place(new Label{Text=s,TextAlign=ContentAlignment.MiddleLeft},x,y,w);
    Button Btn(string s,int x,int y,int w,Action click,bool primary=false){
        Button b=new(){Text=s,FlatStyle=FlatStyle.Flat,BackColor=primary?blue:Color.White,ForeColor=primary?Color.White:blue,Cursor=Cursors.Hand};
        b.FlatAppearance.BorderSize=0;b.Click+=(_,_)=>click();Place(b,x,y,w,38);
        settings.Add(b);return b;
    }
    void Folder(string name,TextBox t,int y){
        Caption(name,24,y,88);Place(t,115,y+3,790,32,true);
        var b=Btn("浏览…",919,y,106,()=>{
            using var dlg=new FolderBrowserDialog{InitialDirectory=Directory.Exists(t.Text)?t.Text:"",ShowNewFolderButton=t==dst};
            if(dlg.ShowDialog()==DialogResult.OK)t.Text=dlg.SelectedPath;
        });
        b.Anchor=AnchorStyles.Top|AnchorStyles.Right;
    }
    readonly DataTable table=new();
    readonly BindingSource binding=new();
    readonly Dictionary<string,Item> rows=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,DataRow> rowByPath=new(StringComparer.OrdinalIgnoreCase);
    readonly DataGridView grid=new(){Dock=DockStyle.Fill,ShowCellErrors=false,ShowRowErrors=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoGenerateColumns=true,
        SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=true,BackgroundColor=Color.White,BorderStyle=BorderStyle.None,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.None};
    readonly TabControl tabs=new();
    readonly TextBox search=new(){PlaceholderText="文件名、编码、分辨率或状态"};
    readonly Label detail=new(){AutoEllipsis=true},gpu=new(){Text="正在检测 GPU…",TextAlign=ContentAlignment.MiddleRight};
    readonly TextBox gameNames=new(){PlaceholderText="其他游戏进程名，用逗号分隔"};
    readonly CheckBox audio=new(){Text="高码率音频转 AAC"},idle=new(){Text="仅空闲时处理"},game=new(){Text="全屏或游戏时暂停"},
        timed=new(){Text="定时开始"},end=new(){Text="定时停止"},power=new(){Text="完成后关机"};
    readonly ComboBox concurrency=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly NumericUpDown idleMinutes=new(){Minimum=1,Maximum=180,Value=5};
    readonly DateTimePicker from=new(){Format=DateTimePickerFormat.Custom,CustomFormat="MM-dd HH:mm",ShowUpDown=true,Value=DateTime.Now.AddHours(1)};
    readonly DateTimePicker until=new(){Format=DateTimePickerFormat.Custom,CustomFormat="MM-dd HH:mm",ShowUpDown=true,Value=DateTime.Now.AddHours(8)};
    readonly System.Windows.Forms.Timer clock=new(){Interval=1500};
    readonly ManualResetEventSlim allow=new(true);
    volatile bool extra;
    bool polling,active,historyView;
    string reason="",scanned="";
    Button select,clear;
    void AddTab(string name,Control c){
        var page=new TabPage(name){BackColor=Color.White,Padding=new Padding(5)};
        c.Dock=DockStyle.Fill;page.Controls.Add(c);tabs.TabPages.Add(page);
    }
    readonly ComboBox policy=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    public MainWindow(){
        SuspendLayout();
        Text="视频压缩助手  5.0    /    NVIDIA NVENC";
        Font=new Font("Microsoft YaHei UI",9.5f);
        BackColor=Color.FromArgb(242,246,251);ForeColor=Color.FromArgb(30,48,74);
        ClientSize=new Size(1050,766);MinimumSize=new Size(1050,648);StartPosition=FormStartPosition.CenterScreen;
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        Place(new Label{Text="视频压缩助手",Font=new Font(Font.FontFamily,16,FontStyle.Bold)},22,11,205,39);
        Place(gpu,235,14,790,29,true);
        Folder("源目录",src,53);Folder("副本目录",dst,96);
        codec.Items.AddRange(["双编码择优","AV1 · NVENC","H.265 · NVENC"]);codec.SelectedIndex=0;
        format.Items.AddRange(["智能 · 优先 MP4","强制 MP4","强制 MKV","跟随原格式"]);format.SelectedIndex=(int)global::Container.Original;
        Caption("编码",24,143,80);Place(codec,115,146,138);
        Caption("封装",269,143,50);Place(format,318,146,155);
        Caption("预选前 N",484,143,73);Place(limit,557,146,86);
        Caption("试压范围",661,143,92);Place(policy,751,146,159);
        InitPresets();
        Btn("扫描列表",24,226,112,()=>Start(3));
        Btn("读取参数",144,226,105,()=>Start(4));
        Btn("仅试压",257,226,100,()=>Start(1));
        Btn("生成合格副本",365,226,137,()=>Start(2),true);
        Btn("同步对比",510,226,112,Preview);
        Btn("测显卡",630,226,78,()=>Start(0));
        pause=Btn("暂停",811,226,102,()=>{
            if(gate.IsSet){gate.Reset();pause.Text="继续";Log("当前步骤结束后暂停");}
            else{gate.Set();pause.Text="暂停";Log("继续处理");}
        });
        stop=Btn("停止",921,226,104,()=>{cancel?.Cancel();gate.Set();allow.Set();});
        settings.Remove(stop);settings.Remove(pause);stop.Enabled=pause.Enabled=false;
        Place(search,24,279,280);
        select=Btn("勾选可见",316,273,106,()=>Toggle(true));clear=Btn("取消可见",430,273,106,()=>Toggle(false));
        Btn("读取历史",544,273,104,()=>Start(5));
        policy.Items.AddRange(["标准试压","仅高码率","含高效编码"]);policy.SelectedIndex=0;
        settings.Add(policy);
        Btn("仅选通过",660,273,113,()=>Pick(true));Btn("导出 Excel",784,273,126,ExportReport);
        Btn("筛选与列",921,273,104,()=>tabs.SelectedIndex=4);
        InitWorkspace();
        var panel=new Panel{AutoScroll=true};
        AddTab("调度与音频",panel);InitTasks();AddTab("运行日志",output);InitExtra();
        void Setting(Control c,int x,int y,int w){c.SetBounds(x,y,w,30);panel.Controls.Add(c);settings.Add(c);}
        void Hint(string t,int x,int y,int w)=>Setting(new Label{Text=t,TextAlign=ContentAlignment.MiddleLeft},x,y,w);
        concurrency.Items.AddRange(["均衡 · 自动","静默 · 单路","极速 · 双路"]);concurrency.SelectedIndex=0;
        Setting(concurrency,14,12,173);Setting(audio,211,10,193);
        Hint("仅限单声道或双声道，默认复制原音轨。HDR 和高位深素材自动跳过。",410,10,550);
        Setting(game,14,55,180);Setting(gameNames,209,57,294);
        Setting(idle,535,55,139);Setting(idleMinutes,675,57,70);Hint("分钟",750,55,60);
        Setting(timed,14,104,112);Setting(from,127,105,159);Setting(end,314,104,110);Setting(until,425,105,159);
        Setting(power,622,104,158);
        Hint("定时仅对本次试压或生成任务生效，请保持程序运行。暂停在检查点生效，定时停止会中断当前文件。",14,151,935);
        Hint("均衡模式按 CPU、编解码负载、显存和温度调节并发。关机仅适用于无失败且有新副本的任务。",14,188,935);
        settings.AddRange([src,dst,codec,format,limit,quality,saving]);
        Place(detail,24,669,1002,29,true);Place(status,24,702,1002,30,true);Place(bar,24,738,1002,8,true);
        foreach(var c in new Control[]{detail,status,bar})c.Anchor=AnchorStyles.Bottom|AnchorStyles.Left|AnchorStyles.Right;
        detail.Text="扫描列出全部视频，按大小预选前 N 个，0 表示全选。任务只处理已勾选项。";
        LayoutWorkbench();
        ResumeLayout(true);
        InitTable();
        InitActions();
        src.TextChanged+=(_,_)=>ResetList();
        limit.ValueChanged+=(_,_)=>{if(directoryList&&cancel==null)Preselect();};
        clock.Tick+=(_,_)=>Tick();Shown+=(_,_)=>{if(Width>Screen.FromControl(this).WorkingArea.Width||Height>Screen.FromControl(this).WorkingArea.Height)WindowState=FormWindowState.Maximized;LoadSettings();Palette();clock.Start();Tick();};
        FormClosing+=(_,e)=>{if(cancel!=null){closing=true;e.Cancel=true;cancel.Cancel();gate.Set();allow.Set();}else {clock.Stop();SaveSettings();}};
    }
    void InitTable(){
        table.Columns.Add("选",typeof(bool));
        foreach(string s in new[]{"文件","状态","实时进度","原片","预计副本","参考范围","可信度","预计变化","预计幅度","实际副本","实际变化","实际幅度","原因","源 Mbps","预计 Mbps","分辨率","源编码","择优","CQ","VMAF","P5","SSIM","模型","NVENC","场景数","单项设置","成品分","成品 P5","成品 SSIM","色带变化","XPSNR Y","路径"})
            table.Columns.Add(s,s is "实时进度" or "可信度" or "参考范围" or "模型" or "NVENC" or "文件" or "状态" or "原因" or "分辨率" or "源编码" or "择优" or "单项设置" or "路径"?typeof(string):typeof(double));
        grid.CellFormatting+=FormatCell;
        // DataTable key comparison folds distinct full-width and half-width file names.
        binding.DataSource=table;grid.DataSource=binding;grid.RowTemplate.Height=LogicalToDeviceUnits(29);grid.EnableHeadersVisualStyles=false;
        grid.ColumnHeadersDefaultCellStyle.BackColor=Color.FromArgb(228,237,250);
        grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(247,250,254);
        grid.GridColor=Color.FromArgb(228,233,241);
        grid.DataBindingComplete+=(_,_)=>{
            if(grid.Tag!=null||grid.Columns.Count!=33)return;
            int[] widths=[42,166,87,195,105,110,206,82,145,105,108,143,110,162,97,105,107,85,77,55,80,72,83,156,145,80,155,85,97,110,103,103,200];
            for(int i=0;i<widths.Length;i++){var col=grid.Columns[i];col.ReadOnly=i!=0;col.Width=LogicalToDeviceUnits(widths[i]);}
            grid.Columns["路径"].Visible=false;grid.Tag=true;
            grid.Columns["CQ"].HeaderText="试压 CQ";grid.Columns["CQ"].Width=LogicalToDeviceUnits(96);
            grid.Columns["文件"].Frozen=true;SetVisible(basic);
        };
        grid.CurrentCellDirtyStateChanged+=(_,_)=>{if(grid.IsCurrentCellDirty)grid.CommitEdit(DataGridViewDataErrorContexts.Commit);};
        grid.DataError+=(_,e)=>{
            e.ThrowException=false;
            Log($"表格错误  行 {e.RowIndex+1} 列 {e.ColumnIndex+1}  {e.Context}  {e.Exception}");
            status.Text="表格更新异常，请核对勾选项。详情见运行日志。";
        };
        grid.SelectionChanged+=(_,_)=>{
            if(!describing&&IsHandleCreated){
                describing=true;
                BeginInvoke(()=>{describing=false;if(!IsDisposed)Describe();});
            }
        };
        grid.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0&&e.ColumnIndex!=0&&cancel==null)Preview();};
        search.TextChanged+=(_,_)=>{debounce.Stop();debounce.Start();};
    }
    bool directoryList,describing,batchLoading;
    Engine runningEngine;
    readonly HashSet<string> front=new(StringComparer.OrdinalIgnoreCase);
    void ResetList(){
        grid.CancelEdit();grid.CurrentCell=null;
        front.Clear();restored=null;directoryList=false;found=0;overrides.Clear();historyView=false;table.Clear();
        totals=new();selectionDirty=true;rows.Clear();rowByPath.Clear();scanned="";inspector.Clear();detail.Text="";
    }
    async Task FillList(IEnumerable<Item> entries,CancellationToken token){
        batchLoading=true;binding.RaiseListChangedEvents=false;table.BeginLoadData();
        try{
            int count=0;
            foreach(var it in entries){
                token.ThrowIfCancellationRequested();
                UpdateRow(it);
                if(++count%2000==0)await Task.Yield();
            }
        }catch{ResetList();throw;}
        finally{
            table.EndLoadData();batchLoading=false;binding.RaiseListChangedEvents=true;
            binding.ResetBindings(false);selectionDirty=true;
        }
    }
    int Preselect(){
        grid.EndEdit();
        int n=limit.Value==0?table.Rows.Count:Math.Min(table.Rows.Count,(int)limit.Value);
        // DataTable retains scan order even when the view is sorted or filtered.
        BatchSelection((row,i)=>i<n);
        status.Text=$"已列出全部 {table.Rows.Count} 个视频，按大小预选 {n} 个。预选前 N 设为 0 可全选。";
        return n;
    }
    void BatchSelection(Func<DataRow,int,bool> selectRow){
        binding.RaiseListChangedEvents=false;table.BeginLoadData();
        try{
            int i=0;foreach(DataRow row in table.Rows){
                bool value=selectRow(row,i++);
                if((bool)row["选"]!=value)row["选"]=value;
            }
        }finally{table.EndLoadData();binding.RaiseListChangedEvents=true;binding.ResetBindings(false);selectionDirty=true;}
    }
    void Toggle(bool check){
        grid.EndEdit();
        var list=table.DefaultView.Cast<DataRowView>().Select(v=>v.Row).ToArray();
        var visible=list.ToHashSet();BatchSelection((row,_)=>visible.Contains(row)?check:(bool)row["选"]);
    }
    Item Current()=>grid.CurrentRow?.DataBoundItem is DataRowView r&&rows.TryGetValue((string)r["路径"],out var item)?item:null;
    void Describe(){
        var i=Current();
        if(i==null){inspector.Clear();detail.Text="";return;}
        InspectItem(i);
        var d=i.Choice;
        detail.Text=d?.Predicted>0?$"{SizeText(i.Bytes)} → 预计 {SizeText(d.Predicted)}    {Delta(i.Bytes-d.Predicted)}    {d.Codec.Split('_')[0]} 试压 CQ {d.BestQ}    VMAF {d.Score:F2}    SSIM {d.Ssim:F4}    右键查看试压详情":
            (i.Info==null?"":$"{i.Info.Rate:F2} Mbps   ")+(i.Detail.Length>0?i.Detail:i.Path);
    }
    void Preview(){
        var item=Current();
        if(item?.Info==null||!File.Exists(item.Target)||!File.Exists(item.Path)){
            MessageBox.Show(this,"请选中一条已有完整副本且原片仍在的记录。");return;
        }
        using var dialog=new Compare(item);dialog.ShowDialog(this);
    }
    static string Reason(Item item){
        if(item.State=="验收未过")return "成品画质未通过";
        if(item.State is "失败" or "副本异常" or "待复核" or "原片已变化")return item.Detail;
        if(item.State!="跳过")return "";
        if(item.Detail.StartsWith("预计节省不足"))return item.Choice?.Ratio>1?"预计体积增加":"预计节省不足";
        if(item.Detail.Contains("画质未达标"))return "画质未达标";
        return item.Detail.Split('，')[0];
    }
    void UpdateRow(Item it){
        var r=rowByPath.GetValueOrDefault(it.Path);
        var d=it.Choice;var v=it.Info;
        if(r!=null&&it.Bytes==0)it=it with{Bytes=rows[it.Path].Bytes};
        totals.Adjust(rows.GetValueOrDefault(it.Path),-1);totals.Adjust(it,1);
        if(r==null||table.DefaultView.RowFilter.Length>0)selectionDirty=true;
        rows[it.Path]=it;
        long predicted=Forecast(it);
        object[] values=[r?["选"]??true,Path.GetFileName(it.Path),it.State,it.State is "试压中" or "编码中"?activeFiles.GetValueOrDefault(it.Path,""):"",
            it.Bytes>0?it.Bytes:DBNull.Value,predicted>0?predicted:DBNull.Value,
            d?.Upper>0?$"{SizeText(d.Lower)} ～ {SizeText(d.Upper)}":"",d?.Confidence??"",
            predicted>0?it.Bytes-predicted:DBNull.Value,predicted>0&&it.Bytes>0?100d*(it.Bytes-predicted)/it.Bytes:DBNull.Value,
            it.Size>0?it.Size:DBNull.Value,it.Size>0&&it.Bytes>0?it.Bytes-it.Size:DBNull.Value,it.Size>0&&it.Bytes>0?100d*(it.Bytes-it.Size)/it.Bytes:DBNull.Value,
            Reason(it),v==null?DBNull.Value:Math.Round(v.Rate,2),d?.VideoMbps>0?Math.Round(d.VideoMbps,2):DBNull.Value,
            v==null?"":$"{v.Width}×{v.Height}",v?.Codec??"",d?.Codec.Split('_')[0]??"",
            d?.BestQ>0?d.BestQ:d?.Cq>0?d.Cq:DBNull.Value,d?.Score>0?Math.Round(d.Score,2):DBNull.Value,d?.Model?.Length>0?Math.Round(d.LowScore,2):DBNull.Value,d?.Ssim>0?Math.Round(d.Ssim,4):DBNull.Value,
            d?.Model??"",d?.Model?.Length>0?Engine.ModeName(d.Mode):"",d?.Cuts>0?d.Cuts:DBNull.Value,
            OverrideText(it.Path),d?.Final?.Mean is double m?Math.Round(m,2):DBNull.Value,d?.Final?.P5 is double p?Math.Round(p,2):DBNull.Value,
            d?.Final?.Ssim is double ss?Math.Round(ss,4):DBNull.Value,d?.Final?.Cambi is double cb?Math.Round(cb,3):DBNull.Value,
            d?.Final?.Xpsnr is double xp?Math.Round(xp,2):DBNull.Value,it.Path];
        if(r==null)rowByPath.Add(it.Path,table.Rows.Add(values));else r.ItemArray=values;
        if(!batchLoading&&Current()?.Path==it.Path)Describe();
    }
    void Log(string msg){
        if(output.TextLength>100000){output.Select(0,30000);output.SelectedText="";}
        output.AppendText(DateTime.Now.ToString("HH:mm:ss")+"    "+msg+Environment.NewLine);
        output.SelectionStart=output.TextLength;output.ScrollToCaret();
    }
    void Rules(){
        if(!active)return;
        var now=DateTime.Now;
        if(end.Checked&&now>=until.Value){cancel?.Cancel();allow.Set();return;}
        string next=timed.Checked&&now<from.Value?"等待定时开始":game.Checked&&Resources.Game(gameNames.Text)?"前台全屏或游戏":idle.Checked&&!Resources.Idle((int)idleMinutes.Value)?"等待空闲":"";
        if(next=="")allow.Set();else allow.Reset();
        if(next!=reason){reason=next;status.Text=reason==""?"继续任务":reason+"，在检查点等待";Log(status.Text);}
    }
    async void Tick(){
        Rules();if(!batchLoading)RefreshSummary();
        if(polling)return;
        polling=true;
        try{
            var m=await Resources.Load();
            if(!IsDisposed){extra=m.Extra;gpu.Text=m.Text;}
        }catch{extra=false;if(!IsDisposed)gpu.Text="监控不可用，自动并发限制为 1 路";}
        finally{polling=false;}
    }
    async void Start(int mode)=>await Execute(mode);
    async Task Execute(int mode,string only=null){
        if(cancel!=null)return;
        grid.EndEdit();debounce.Stop();ApplyFilter();
        var opt=OptionsNow(mode==2,only!=null) with{Front=front.ToArray()};
        if(mode is 1 or 2 or 3 or 4&&!Path.IsPathFullyQualified(opt.Source)){
            status.Text="请先选择源视频目录";return;
        }
        if(mode is 1 or 2 or 5 or 6&&!Path.IsPathFullyQualified(opt.Output)){
            status.Text="请先选择独立的副本目录";return;
        }
        bool scheduled=mode is 1 or 2;
        if(historyView&&(scheduled||mode==4)){
            MessageBox.Show(this,"历史记录仅供查看。请先点击「扫描列表」，再勾选要处理的文件。");return;
        }
        bool shutdown=mode==2&&power.Checked;
        if(scheduled&&end.Checked&&(until.Value<=DateTime.Now||timed.Checked&&until.Value<=from.Value)){
            MessageBox.Show(this,"停止时间应晚于当前时间和开始时间。");return;
        }
        var files=scanned==opt.Source&&scanned!=""?table.AsEnumerable().Where(r=>(bool)r["选"]).Select(r=>new FileInfo((string)r["路径"])).ToList():null;
        if(mode==6){
            if(historyView)files=table.DefaultView.Cast<DataRowView>().Where(r=>rows[(string)r["路径"]].Target!="").Select(r=>new FileInfo((string)r["路径"])).ToList();
            if(files==null||files.Count==0){status.Text="请先扫描并勾选原片，或筛选历史副本。";return;}
            if(MessageBox.Show(this,$"即将只读核验 {files.Count} 组原片和副本。逐一读取完整文件可能耗时较长，不会执行替换。","替换前检查",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        }
        if(scheduled&&only==null&&files!=null&&restored?.Settings is Options prior&&prior.Full==opt.Full&&Integrity.SamePath(prior.Output,opt.Output))
            opt=opt with{BatchId=prior.BatchId};
        if(only!=null)files=[new FileInfo(only)];
        if(mode is 1 or 2 or 4&&files?.Count==0){MessageBox.Show(this,"请勾选任务。");return;}
        if(mode==2){
            string range=files!=null?$"勾选的 {files.Count} 个文件":opt.Limit==0?"全部视频":$"体积最大的 {opt.Limit} 个视频";
            if(files!=null&&only==null){
                int hidden=files.Count-table.DefaultView.Cast<DataRowView>().Count(row=>(bool)row["选"]);
                if(hidden>0)range+=$"（含被筛选隐藏的 {hidden} 项）";
            }
            if(MessageBox.Show(this,$"{range}，保留全部原片。\n场景模式 {(opt.Scenes?"已启用（实验）":"关闭")}   P5 ≥ {opt.P5}   单项设置 {files?.Count(f=>overrides.ContainsKey(f.FullName))??0} 项\n输出至 {opt.Output}\n{codec.Text}  ·  {format.Text}  ·  {(opt.Audio?"允许 AAC 转码":"复制音轨")}"+(shutdown?"\n\n注意！成功完成后将倒计时 60 秒关机，请保存其他工作。":""),
            "确认生成副本",MessageBoxButtons.OKCancel,MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        }
        if(scheduled&&awake.Checked&&SetThreadExecutionState(0x80000001)==0)Log("系统未接受防休眠请求");
        if(scheduled){SaveSettings();processed=0;difference=0;activeFiles.Clear();elapsed.Restart();}
        cancel=new();gate.Set();allow.Set();stop.Enabled=true;pause.Enabled=mode is 1 or 2 or 3 or 4 or 6;
        var token=cancel.Token;
        var workerMode=concurrency.SelectedIndex;
        settings.ForEach(c=>c.Enabled=false);grid.ReadOnly=true;bar.Value=0;
        status.Text="准备中…";reason="";active=scheduled;Rules();
        var sw=Stopwatch.StartNew();
        if(mode==0)tabs.SelectedIndex=3;else tabs.SelectedIndex=0;
        var engine=new Engine(opt,s=>Invoke(()=>Log(s)),(i,n,b)=>Invoke(()=>{
            bar.Value=n==0?0:(int)(100d*i/n);
            eta=n>i&&i>0?$"预计剩余 {TimeSpan.FromSeconds(sw.Elapsed.TotalSeconds*(n-i)/i):g}":"";
            if(reason=="")status.Text=n==0?$"扫描中   已找到 {i} 个视频":$"{i} / {n}    副本比原片小 {b/1073741824d:F2} GiB    用时 {sw.Elapsed:hh\\:mm\\:ss}    预计剩余 {TimeSpan.FromSeconds(sw.Elapsed.TotalSeconds*(n-i)/i):g}";
        }),token,gate,new Events(it=>Invoke(()=>OnItem(it,mode==4)),()=>workerMode==2||extra,()=>allow.Wait(token),Live));
        try{
            if(mode==0)await Task.Run(engine.TestGpu);
            else if(mode==5){
                var history=await Task.Run(()=>Engine.History(opt.Output,token));
                ResetList();ClearFilters();historyView=true;
                await FillList(history,token);
                var copies=history.Where(Integrity.Counted).ToList();
                status.Text=$"历史记录 {history.Count} 个文件  ·  已验证副本 {copies.Count} 个  ·  体积差 {copies.Sum(x=>x.Bytes-x.Size)/1073741824d:F2} GiB  ·  原片保留";
                return;
            }else{
                if(scheduled)await Task.Run(()=>allow.Wait(token));
                if(mode==3||files==null){
                    files=await Task.Run(engine.Scan);
                    ResetList();found=engine.Scanned;ClearFilters();scanned=opt.Source;
                    await FillList(files.Select(f=>new Item(f.FullName,f.Length)),token);
                    directoryList=true;
                    int selected=Preselect();
                    if(mode!=3)files=files.Take(selected).ToList();
                }
                if(mode==4)await Task.Run(()=>engine.Inspect(files));
                if(mode==6)await Task.Run(()=>engine.VerifyCopies(files));
                if(scheduled){runningEngine=engine;await Task.Run(()=>engine.Batch(files));}
                if(mode==6)status.Text=$"替换前检查  通过 {engine.Completed} 项    需处理 {engine.Failures} 项    未修改原片";
                else if(mode!=3)status.Text=
                    $"本次 {files.Count} 项   成功 {engine.Completed}   跳过 {files.Count-engine.Completed-engine.Failures-engine.Interrupted}   取消 {engine.Interrupted}   失败 {engine.Failures}   体积差 {engine.Saved/1073741824d:F2} GiB   原片保留";
            }
            bar.Value=100;active=false;
            if(shutdown&&icon.Visible){Show();WindowState=FormWindowState.Normal;icon.Visible=false;}
            if(shutdown&&engine.Interrupted==0&&engine.Completed>0&&engine.Failures==0&&!closing){
                pause.Enabled=false;stop.Text="取消关机";
                for(int t=60;t>0;t--){status.Text=$"将在 {t} 秒后关机，点击右上方「取消关机」可阻止。";await Task.Delay(1000,token);}
                token.ThrowIfCancellationRequested();
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"shutdown.exe"),"/s /t 0"){UseShellExecute=false,CreateNoWindow=true});
            }
        }
        catch(OperationCanceledException){status.Text="已停止，保留已完成副本，不执行关机";Log(status.Text);}
        catch(Exception e){status.Text="任务停止   "+e.Message;Log(e.ToString());}
        finally{
            if(scheduled){
                activeFiles.Clear();
                foreach(var it in rows.Values.Where(i=>i.State is "分析中" or "试压中" or "编码中" or "校验中" or "成品验收").ToArray())
                    UpdateRow(it with{State="已中断",Detail="未完成，可重新开始。"});
            }
            runningEngine=null;active=false;allow.Set();cancel.Dispose();cancel=null;settings.ForEach(c=>c.Enabled=true);
            grid.ReadOnly=false;foreach(DataGridViewColumn col in grid.Columns)col.ReadOnly=col.Index!=0;
            grid.ReadOnly=historyView;
            stop.Enabled=pause.Enabled=false;pause.Text="暂停";stop.Text="停止";power.Checked=false;
            if(scheduled&&!closing&&icon.Visible)
                icon.ShowBalloonTip(5000,"视频压缩助手",status.Text,ToolTipIcon.Info);
            if(scheduled){SetThreadExecutionState(0x80000000);elapsed.Stop();activeFiles.Clear();}
            eta="";RefreshSummary();if(closing)Close();
        }
    }
}





