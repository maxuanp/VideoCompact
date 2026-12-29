using System.Text.Json;
partial class MainWindow{
    record Preferences(string Source,string Output,int Codec,int Format,int Policy,int Limit,int Preset,int Vmaf,decimal Ssim,int Saving,
        int Workers,bool Audio,bool Idle,int Minutes,bool Game,string Games,int Width,int Height,bool Maximized,Dictionary<string,int> Columns,decimal Low=90,bool Adaptive=true,bool Priority=true,bool Scenes=false,Advanced Extra=null,string[] Visible=null,int Theme=0,string[] Order=null,string Sort="");
    static readonly string prefFile=Path.Combine(Path.GetDirectoryName(typeof(MainWindow).Assembly.Location),"settings.json");
    void SaveSettings(){
        var bounds=WindowState==FormWindowState.Normal?Bounds:RestoreBounds;
        int Logical(int pixels)=>(int)Math.Round(pixels*96d/DeviceDpi);
        var p=new Preferences(src.Text,dst.Text,codec.SelectedIndex,format.SelectedIndex,policy.SelectedIndex,(int)limit.Value,preset.SelectedIndex,
            (int)quality.Value,ssim.Value,(int)saving.Value,concurrency.SelectedIndex,audio.Checked,idle.Checked,(int)idleMinutes.Value,game.Checked,gameNames.Text,
            Logical(bounds.Width),Logical(bounds.Height),WindowState==FormWindowState.Maximized,
            grid.Columns.Cast<DataGridViewColumn>().Where(c=>c.Visible).ToDictionary(c=>c.Name,c=>Logical(c.Width)),low.Value,adaptive.Checked,priority.Checked,scenes.Checked,CurrentAdvanced(),grid.Columns.Cast<DataGridViewColumn>().Where(c=>c.Visible).Select(c=>c.Name).ToArray(),theme.SelectedIndex,grid.Columns.Cast<DataGridViewColumn>().OrderBy(c=>c.DisplayIndex).Select(c=>c.Name).ToArray(),table.DefaultView.Sort);
        try{
            string tmp=prefFile+"."+Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp,JsonSerializer.Serialize(p));File.Move(tmp,prefFile,true);
        }catch(Exception e){MessageBox.Show(this,"设置未保存。"+e.Message);}
    }
    void LoadSettings(){
        if(!File.Exists(prefFile))return;
        try{
            var p=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(prefFile));
            if(p==null)return;
            theme.SelectedIndex=Math.Clamp(p.Theme,0,2);
            AdvancedSettings(p.Extra);if(p.Visible!=null)SetVisible(p.Visible);
            src.Text=p.Source;dst.Text=p.Output;codec.SelectedIndex=p.Codec;format.SelectedIndex=p.Format;policy.SelectedIndex=p.Policy;
            limit.Value=p.Limit;preset.SelectedIndex=p.Preset;quality.Value=p.Vmaf;ssim.Value=p.Ssim;saving.Value=p.Saving;
            low.Value=p.Low;adaptive.Checked=p.Adaptive;priority.Checked=p.Priority;scenes.Checked=p.Scenes;
            concurrency.SelectedIndex=p.Workers;audio.Checked=p.Audio;idle.Checked=p.Idle;idleMinutes.Value=p.Minutes;game.Checked=p.Game;gameNames.Text=p.Games;
            var area=Screen.FromControl(this).WorkingArea;
            Size=new Size(Math.Min(area.Width,LogicalToDeviceUnits(p.Width)),Math.Min(area.Height,LogicalToDeviceUnits(p.Height)));
            CenterToScreen();
            if(p.Order!=null)foreach(string column in p.Order.Reverse())
                if(grid.Columns.Contains(column)&&!grid.Columns[column].Frozen)grid.Columns[column].DisplayIndex=2;
            if(!string.IsNullOrWhiteSpace(p.Sort))table.DefaultView.Sort=p.Sort;
            if(p.Maximized)WindowState=FormWindowState.Maximized;
            foreach(DataGridViewColumn col in grid.Columns)
                if(p.Columns!=null&&p.Columns.TryGetValue(col.Name,out int width))col.Width=LogicalToDeviceUnits(Math.Clamp(width,28,1800));
        }catch(Exception ex){Log("部分设置无法恢复。"+ex.Message);}
    }
}

