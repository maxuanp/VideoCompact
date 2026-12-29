using System.Diagnostics;
using System.Text.Json;
using System.Collections.Concurrent;

partial class MainWindow{
    readonly NumericUpDown low=new(){Minimum=0,Maximum=100,Value=90};
    readonly CheckBox adaptive=new(){Text="NVENC 参数择优",Checked=true},scenes=new(){Text="分场景编码（实验）"},priority=new(){Text="每小时收益优先",Checked=true};
    readonly ComboBox plans=new(){MaxLength=60};
    readonly Label performance=new(){TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,ForeColor=blue};
    readonly ConcurrentDictionary<string,string> activeFiles=new(StringComparer.OrdinalIgnoreCase);
    record Plan(Options Parameters,int Concurrency);
    readonly Dictionary<string,Plan> named=new(StringComparer.OrdinalIgnoreCase);
    readonly Stopwatch elapsed=new();
    long processed,difference;
    static string PlanFile=>Path.Combine(Path.GetDirectoryName(prefFile),"plans.json");
    Options OptionsNow(bool full,bool force=false)=>new(src.Text.Trim(),dst.Text.Trim(),new[]{"auto","av1_nvenc","hevc_nvenc"}[codec.SelectedIndex],
        (int)limit.Value,(int)quality.Value,(int)saving.Value,full,(Container)format.SelectedIndex,audio.Checked,
        concurrency.SelectedIndex==1?1:2,(Screening)policy.SelectedIndex,(double)ssim.Value,new(overrides),force,(double)low.Value,
        adaptive.Checked,scenes.Checked,priority.Checked,Advanced:CurrentAdvanced());
    void ApplyPlan(Options o){
        AdvancedSettings(o.Advanced);
        codec.SelectedIndex=o.Codec=="auto"?0:o.Codec=="av1_nvenc"?1:2;
        format.SelectedIndex=(int)o.Format;policy.SelectedIndex=(int)o.Policy;
        quality.Value=o.Quality;ssim.Value=(decimal)o.Ssim;saving.Value=o.Saving;low.Value=(decimal)o.P5;
        int index=Array.FindIndex(profiles,p=>p.Q==quality.Value&&p.S==ssim.Value);
        preset.SelectedIndex=index<0?4:index;low.Value=(decimal)o.P5;
        adaptive.Checked=o.Adaptive;scenes.Checked=o.Scenes;priority.Checked=o.Prioritize;audio.Checked=o.Audio;
        concurrency.SelectedIndex=o.Workers==1?1:0;
    }
    void InitTasks(){
        var page=new Panel{AutoScroll=true};
        AddTab("队列与方案",page);
        void Put(Control c,int x,int y,int w){
            c.SetBounds(x,y,w,33);page.Controls.Add(c);settings.Add(c);
        }
        void Note(string text,int x,int y,int w)=>Put(new Label{Text=text,TextAlign=ContentAlignment.MiddleLeft},x,y,w);
        void ActionButton(string title,int x,int y,int w,Action action){
            var b=new Button{Text=title,FlatStyle=FlatStyle.Flat,BackColor=Color.White,ForeColor=blue};
            b.Click+=(_,_)=>{try{action();}catch(Exception e){MessageBox.Show(this,e.Message);}};
            Put(b,x,y,w);
        }
        Put(adaptive,12,9,193);Put(priority,222,9,200);Put(scenes,451,9,219);
        Note("最低 P5",710,9,90);Put(low,803,9,83);
        Note("P5 用于检查低分帧。分场景仅用于正式生成，适合恒定帧率素材，需额外临时空间。",12,45,933);
        Note("方案名称",12,89,92);Put(plans,105,90,235);
        ActionButton("保存方案",355,88,120,()=>{
            string key=plans.Text.Trim();
            if(key.Length==0)throw new Exception("请输入一个方案名。");
            if(named.ContainsKey(key)&&MessageBox.Show(this,"更新同名方案？","保存方案",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
            named[key]=new(OptionsNow(false) with{Source="",Output="",Overrides=null},concurrency.SelectedIndex);
            File.WriteAllText(PlanFile+".tmp",JsonSerializer.Serialize(named));File.Move(PlanFile+".tmp",PlanFile,true);
            if(!plans.Items.Contains(key))plans.Items.Add(key);status.Text="已保存方案  "+key;
        });
        ActionButton("应用方案",486,88,120,()=>{
            if(!named.TryGetValue(plans.Text.Trim(),out var p))throw new Exception("请选择已保存的方案。");
            ApplyPlan(p.Parameters);concurrency.SelectedIndex=p.Concurrency;status.Text="已应用方案，单项设置仍然优先。";
        });
        try{
            if(File.Exists(PlanFile))foreach(var pair in JsonSerializer.Deserialize<Dictionary<string,Plan>>(File.ReadAllText(PlanFile))){
                named[pair.Key]=pair.Value;plans.Items.Add(pair.Key);
            }
        }catch(Exception e){Log("方案加载失败 "+e.Message);}
        ActionButton("恢复未完成队列",12,145,181,()=>RestoreQueue(false));
        ActionButton("载入失败项重试",205,145,181,()=>RestoreQueue(true));
        Note("载入副本目录中保存的任务。核对列表后点「仅试压」或「生成合格副本」。",12,186,954);
    }
    Pending restored;
    void RestoreQueue(bool failed){
        var queue=Library.Available(dst.Text.Trim(),failed);
        var p=queue.FirstOrDefault();
        if(queue.Count>1){
            using var dialog=new Form{Text=failed?"选择失败批次":"选择待恢复的批次",Font=Font,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(780,325)};
            var list=new ListBox{Dock=DockStyle.Fill,HorizontalScrollbar=true};
            foreach(var entry in queue)list.Items.Add($"{entry.Created:yyyy-MM-dd HH:mm}    {(entry.Settings.Full?"正式编码":"仅试压")}    {entry.Paths.Length} 项    {entry.Settings.Source}");
            list.SelectedIndex=0;
            var load=new Button{Text="载入所选批次",DialogResult=DialogResult.OK,Dock=DockStyle.Bottom,Height=44};
            dialog.Controls.AddRange([list,load]);dialog.AcceptButton=load;
            if(dialog.ShowDialog(this)!=DialogResult.OK||list.SelectedIndex<0)return;
            p=queue[list.SelectedIndex];
        }
        if(p==null||p.Paths.Length==0){status.Text=failed?"没有待重试的失败项":"没有未完成的任务";return;}
        var o=p.Settings;
        if(!string.Equals(Path.GetFullPath(dst.Text.Trim()),Path.GetFullPath(o.Output),StringComparison.OrdinalIgnoreCase))
            throw new IOException("原任务的副本目录已变化，请选择原目录。");
        src.Text=o.Source;limit.Value=o.Limit;ApplyPlan(o);ResetList();ClearFilters();
        if(o.Overrides!=null)foreach(var e in o.Overrides)overrides[e.Key]=e.Value;
        if(o.Front!=null)front.UnionWith(o.Front);restored=p;scanned=o.Source;found=p.Paths.Length;
        table.BeginLoadData();
        try{foreach(string path in p.Paths){
            var f=new FileInfo(path);UpdateRow(new(path,f.Exists?f.Length:0,State:failed?"待重试":"待恢复"));
        }}finally{table.EndLoadData();}
        grid.ReadOnly=false;
        foreach(DataGridViewColumn col in grid.Columns)col.ReadOnly=col.Index!=0;
        tabs.SelectedIndex=0;power.Checked=false;timed.Checked=false;end.Checked=false;
        status.Text=$"已载入 {found} 项，原任务为{(o.Full?"生成合格副本":"仅试压")}。请核对后手动开始。";
        RefreshSummary();
    }
    void Live(string path,string message){
        if(message.Length==0)activeFiles.TryRemove(path,out _);else activeFiles[path]=message;
    }
    void OnItem(Item it,bool inspecting){
        if(inspecting&&it.Info!=null&&rows.TryGetValue(it.Path,out var old)&&old.Bytes==it.Bytes&&
           old.SourceTicks==it.SourceTicks&&(old.Choice!=null||old.Size>0)){
            UpdateRow(old.Size>0&&!Engine.CopyMatches(old)
                ?it with{State="副本异常",Detail="副本不存在、不可访问或已变更，请核对文件。"}
                :old with{Info=it.Info});
            return;
        }
        if(it.State=="已生成"){processed+=it.Bytes;difference+=it.Bytes-it.Size;}
        UpdateRow(it);
    }
    readonly HashSet<string> lastActive=new(StringComparer.OrdinalIgnoreCase);
    void ShowSpeed(){
        foreach(string path in lastActive.Concat(activeFiles.Keys).Distinct().ToArray()){
            var row=rowByPath.GetValueOrDefault(path);
            if(row!=null)row["实时进度"]=runningEngine?.Running(path)?.Paused==true?"暂停请求已提交":activeFiles.GetValueOrDefault(path,"");
        }
        lastActive.Clear();lastActive.UnionWith(activeFiles.Keys);
        double hours=Math.Max(1,elapsed.Elapsed.TotalSeconds)/3600;
        performance.Text=elapsed.ElapsedTicks==0?"可在「队列与方案」中恢复任务、设置低分帧门槛和分场景编码":
            $"处理 {processed/1e9/hours:F1} GB/h    体积差 {difference/1e9/hours:F1} GB/h    "+string.Join("     ",activeFiles.Select(e=>{
                var name=Path.GetFileName(e.Key);
                return (name.Length>16?name[..16]+"…":name)+"  "+e.Value;
            }));
    }
}
