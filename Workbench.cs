using System.Data;
using Microsoft.Win32;

sealed class Totals{
    public long Source,Estimate,Delta,Actual;
    public int Passed,Verified,Review,Av1,Hevc;
    public void Adjust(Item it,int sign){
        if(it==null)return;
        Source+=sign*it.Bytes;
        if(it.State=="试压通过"&&it.Choice?.Predicted>0){
            Passed+=sign;
            Estimate+=sign*(it.Bytes-it.Choice.Predicted);
        }
        if(Integrity.Counted(it)){
            if(it.Choice.Codec=="av1_nvenc")Av1+=sign;
            if(it.Choice.Codec=="hevc_nvenc")Hevc+=sign;
            Verified+=sign;
            Actual+=sign*it.Size;Delta+=sign*(it.Bytes-it.Size);
        }
        if(it.State is "失败" or "待复核" or "副本异常" or "原片已变化" or "验收未过")Review+=sign;
    }
}
partial class MainWindow{
    Totals totals=new();
    readonly Label[] cards=Enumerable.Range(0,5).Select(_=>new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,Padding=new Padding(12,0,0,0),Margin=new Padding(0,0,7,0)}).ToArray();
    readonly ComboBox theme=new(){DropDownStyle=ComboBoxStyle.DropDownList},scopeFilter=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly CheckBox decode=new(){Text="NVDEC 样片硬解（实验）"};
    readonly System.Windows.Forms.Timer debounce=new(){Interval=250};
    bool dark,selectionDirty=true,readingSpace;
    int chosen,hiddenCount;
    long lastSpace;
    string available="—";
    void LayoutWorkbench(){
        var tuning=new Panel{AutoScroll=true};
        AddTab("输出与画质",tuning);
        foreach(Control control in Controls.Cast<Control>().Where(c=>c.Top>=143&&c.Top<=186).ToArray()){
            int top=control.Top-130;
            tuning.Controls.Add(control);control.Top=top;
        }
        decode.SetBounds(24,103,265,32);settings.Add(decode);tuning.Controls.Add(decode);
        tuning.Controls.Add(new Label{Text="只加速无损样片缓存，解码失败时自动切回 CPU。",Left=300,Top=103,Width=630,Height=32,TextAlign=ContentAlignment.MiddleLeft});
        foreach(Control c in Controls){
            if(c.Top==226)c.Top=143;
            else if(c.Top is 273 or 279)c.Top-=84;
        }
        Btn("校验副本",714,143,93,()=>Start(6));
        gpu.SetBounds(219,12,667,32);gpu.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right;gpu.AutoEllipsis=true;
        theme.Items.AddRange(["跟随系统","浅色","深色"]);theme.SelectedIndex=0;
        Place(theme,903,13,121);theme.Anchor=AnchorStyles.Right|AnchorStyles.Top;
        theme.SelectedIndexChanged+=(_,_)=>Palette();
        search.Width=163;search.PlaceholderText="搜索任务…";
        scopeFilter.Items.AddRange(["所有状态","未完成","试压通过","已验证","需处理","已跳过","仅勾选"]);
        scopeFilter.SelectedIndex=0;Place(scopeFilter,193,195,112);
        scopeFilter.SelectedIndexChanged+=(_,_)=>ApplyFilter();
        var strip=new TableLayoutPanel{ColumnCount=5,RowCount=1,Margin=Padding.Empty,Padding=Padding.Empty};
        strip.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        for(int i=0;i<cards.Length;i++){
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,20));strip.Controls.Add(cards[i],i,0);
            int index=i;
            cards[i].Cursor=Cursors.Hand;
            cards[i].Click+=(_,_)=>{scopeFilter.SelectedIndex=new[]{0,6,2,3,4}[index];tabs.SelectedIndex=0;};
        }
        Place(strip,24,239,1009,61,true);
        Place(summary,24,303,1002,26,true);
        Place(performance,24,330,1002,24,true);
        Place(tabs,22,358,1005,303,true);tabs.Anchor|=AnchorStyles.Bottom;
        InitStatistics();
        grid.AllowUserToOrderColumns=true;
        var hints=new ToolTip();
        hints.SetToolTip(cards[3],"此差额不等于已释放容量。替换前请点击校验副本。");
        FormClosed+=(_,_)=>hints.Dispose();
        grid.CellToolTipTextNeeded+=(_,e)=>{
            if(e.RowIndex>=0&&e.ColumnIndex>=0&&grid.Columns[e.ColumnIndex].Name=="文件")
                e.ToolTipText=grid.Rows[e.RowIndex].Cells["路径"].Value?.ToString();
        };
        debounce.Tick+=(_,_)=>{debounce.Stop();ApplyFilter();};
        FormClosed+=(_,_)=>debounce.Dispose();
        table.ColumnChanged+=(_,e)=>{if(e.Column.ColumnName=="选")selectionDirty=true;};
        dst.TextChanged+=(_,_)=>{available="—";lastSpace=0;};
    }
    async void ReadFreeSpace(){
        if(readingSpace||lastSpace!=0&&Environment.TickCount64-lastSpace<12000)return;
        string path=dst.Text.Trim();readingSpace=true;
        try{
            string value=await Task.Run(()=>Path.IsPathFullyQualified(path)&&!path.StartsWith(@"\\")?
                SizeText(new DriveInfo(Path.GetPathRoot(path)).AvailableFreeSpace):"—");
            if(!IsDisposed&&dst.Text.Trim()==path){available=value;lastSpace=Environment.TickCount64;}
        }catch{available="未知";lastSpace=Environment.TickCount64;}
        finally{readingSpace=false;}
    }
    void UpdateCards(){
        ReadFreeSpace();
        if(stats!=null&&tabs.SelectedIndex==7)metrics.Refresh(totals,rows.Count,elapsed.Elapsed,processed,difference);
        if(selectionDirty){
            selectionDirty=false;
            chosen=table.AsEnumerable().Count(r=>(bool)r["选"]);
            hiddenCount=table.DefaultView.Count==table.Rows.Count?0:chosen-table.DefaultView.Cast<DataRowView>().Count(r=>(bool)r["选"]);
        }
        cards[0].Text=$"全部原片  ·  {rows.Count:N0}\n{SizeText(totals.Source)}";
        cards[1].Text=historyView?$"历史记录\n可见 {table.DefaultView.Count:N0} 项":$"已勾选  ·  {chosen:N0}\n其中隐藏 {hiddenCount:N0} 项";
        cards[2].Text=$"试压通过  ·  {totals.Passed:N0}\n预计省 {SizeText(totals.Estimate)}";
        cards[3].Text=$"已验证  ·  {totals.Verified:N0}\n差额 {SizeText(totals.Delta)}";
        cards[4].Text=$"需处理  ·  {totals.Review:N0}\n输出盘余 {available}";
        summary.Text=$"可见 {table.DefaultView.Count:N0} / {rows.Count:N0}    已验证副本占用 {SizeText(totals.Actual)}    原片保留，差额尚未释放    {eta}";
    }
    void Palette(){
        dark=theme.SelectedIndex==2;
        if(theme.SelectedIndex==0){
            try{dark=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0;}catch{}
        }
        Color bg=dark?Color.FromArgb(21,27,38):Color.FromArgb(239,244,250);
        Color surface=dark?Color.FromArgb(33,42,57):Color.White;
        Color ink=dark?Color.FromArgb(226,234,246):Color.FromArgb(32,51,75);
        Color accent=dark?Color.FromArgb(137,191,255):blue;
        void Style(Control node){
            if(node is DataGridView or NumericUpDown){node.BackColor=surface;node.ForeColor=ink;return;}
            bool primary=node is Button&&node.Text=="生成合格副本";
            node.BackColor=primary?blue:node==this?bg:surface;
            node.ForeColor=primary?Color.White:node is Button?accent:ink;
            if(node is Button b)b.FlatAppearance.BorderSize=0;
            if(node is TextBoxBase or ComboBox or ListBox or Button)return;
            foreach(Control child in node.Controls)Style(child);
        }
        Style(this);stats?.Palette(dark);
        foreach(Control c in Controls)if(c is Label&&c!=summary||c is TableLayoutPanel)c.BackColor=bg;
        cards[2].ForeColor=accent;
        cards[3].ForeColor=dark?Color.Aquamarine:Color.Teal;
        cards[4].ForeColor=dark?Color.SandyBrown:Color.SaddleBrown;
        grid.BackgroundColor=surface;grid.GridColor=dark?Color.FromArgb(58,71,90):Color.FromArgb(222,231,241);
        grid.ColumnHeadersDefaultCellStyle.BackColor=dark?Color.FromArgb(48,61,82):Color.FromArgb(224,235,249);
        grid.ColumnHeadersDefaultCellStyle.ForeColor=ink;
        grid.DefaultCellStyle.BackColor=surface;grid.DefaultCellStyle.ForeColor=ink;
        grid.AlternatingRowsDefaultCellStyle.BackColor=bg;
        grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(39,95,161);grid.DefaultCellStyle.SelectionForeColor=Color.White;
        grid.Invalidate();
    }
}
