using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Forms.Integration;
using W=System.Windows;
using C=System.Windows.Controls;
using M=System.Windows.Media;
using Binding=System.Windows.Data.Binding;

sealed class StatisticsModel:INotifyPropertyChanged{
    public event PropertyChangedEventHandler PropertyChanged;
    public string Counts{get;private set;}
    public string Bytes{get;private set;}
    public string Rate{get;private set;}
    public double Kept{get;private set;}
    public double Done{get;private set;}
    public string Work{get;private set;}
    public string Trend{get;private set;}
    public void Refresh(Totals totals,int count,TimeSpan elapsed,long processed,long difference){
        double original=totals.Actual+totals.Delta;
        Counts=$"已验收  {totals.Verified:N0} / {count:N0}     ·     仅试压通过  {totals.Passed:N0}     ·     需复核或重试  {totals.Review:N0}";
        Done=count==0?0:100d*totals.Verified/count;
        Kept=original==0?0:100d*totals.Actual/original;
        Bytes=original==0?"暂无已验证副本":$"原片  {original/1e6:N1} MB      副本  {totals.Actual/1e6:N1} MB      减小  {100-Kept:F1}%";
        Rate=elapsed.TotalSeconds<=0?"完成首个副本后显示本次速度":$"已运行  {elapsed:g}    处理  {processed/1e9/elapsed.TotalHours:F2} GB/h    容量差  {difference/1e9/elapsed.TotalHours:F2} GB/h";
        Work=$"已验证副本  AV1  {totals.Av1:N0}     HEVC  {totals.Hevc:N0}     ·     其余记录不计入副本容量";
        Trend=$"原片保留，已验证副本额外占用 {totals.Actual/1e6:N1} MB。两者相差 {totals.Delta/1e6:N1} MB。";
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(null));
    }
}
sealed class StatisticsView:C.ScrollViewer{
    readonly C.StackPanel panel=new(){Margin=new W.Thickness(22,14,22,14)};
    public StatisticsView(StatisticsModel model){
        DataContext=model;Content=panel;VerticalScrollBarVisibility=C.ScrollBarVisibility.Auto;
        void Label(string title,string property){
            panel.Children.Add(new C.TextBlock{Text=title,FontSize=15,FontWeight=W.FontWeights.SemiBold,Margin=new W.Thickness(0,7,0,3)});
            var text=new C.TextBlock{FontSize=14,TextWrapping=W.TextWrapping.Wrap};
            text.SetBinding(C.TextBlock.TextProperty,new Binding(property));panel.Children.Add(text);
        }
        void Bar(string property,M.Brush brush){
            var bar=new C.ProgressBar{Maximum=100,Height=9,Foreground=brush,Background=M.Brushes.SlateGray,BorderThickness=new W.Thickness(0),Margin=new W.Thickness(0,7,0,6)};
            bar.SetBinding(C.ProgressBar.ValueProperty,new Binding(property){Mode=System.Windows.Data.BindingMode.OneWay});panel.Children.Add(bar);
        }
        Label("当前列表 · 已验证占比",nameof(model.Counts));Bar(nameof(model.Done),M.Brushes.CornflowerBlue);
        Label("已验证副本 · 占原片体积比例",nameof(model.Bytes));Bar(nameof(model.Kept),M.Brushes.MediumSeaGreen);
        Label("存储与编码",nameof(model.Work));
        var note=new C.TextBlock{FontSize=14,TextWrapping=W.TextWrapping.Wrap};
        note.SetBinding(C.TextBlock.TextProperty,new Binding(nameof(model.Trend)));panel.Children.Add(note);
        Label("本次任务",nameof(model.Rate));
    }
    public void Palette(bool dark){
        Background=dark?new M.SolidColorBrush(M.Color.FromRgb(33,42,57)):M.Brushes.White;
        Foreground=dark?M.Brushes.WhiteSmoke:M.Brushes.MidnightBlue;
    }
}
partial class MainWindow{
    readonly StatisticsModel metrics=new();
    StatisticsView stats;
    void InitStatistics(){
        var host=new ElementHost();
        AddTab("数据统计",host);
        tabs.SelectedIndexChanged+=(_,_)=>{
            if(tabs.SelectedTab!=host.Parent)return;
            if(stats==null){stats=new StatisticsView(metrics);host.Child=stats;stats.Palette(dark);}
            metrics.Refresh(totals,rows.Count,elapsed.Elapsed,processed,difference);
        };
    }
}
