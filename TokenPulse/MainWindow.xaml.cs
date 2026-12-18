using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Globalization;

namespace TokenPulse;

public partial class MainWindow : Window
{
    readonly LogReader source=new();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(2)};
    Reading? data;
    bool running, ready, compact, changing, closed;
    Rect before;
    WindowState normalState;
    string selected="";
    record Option(string Id,string Name) { public override string ToString()=>Name; }
    List<Option> choices=[new("","全部会话")];
    List<Measure> displayed=[];
    static readonly Brush amber=new SolidColorBrush(Color.FromRgb(245,191,115));
    static readonly Brush light=new SolidColorBrush(Color.FromRgb(83,227,185));
    static readonly Brush grey=new SolidColorBrush(Color.FromRgb(153,167,185));
    public MainWindow()
    {
        InitializeComponent();
        Height=Math.Max(MinHeight,Math.Min(Height,SystemParameters.WorkArea.Height-16));
        Width=Math.Max(MinWidth,Math.Min(Width,SystemParameters.WorkArea.Width-16));
        Spark.Tiny=true;
        Scope.ItemsSource=choices; Scope.SelectedIndex=0;
        ready=true;
        Closed+=(_,_)=>{closed=true;timer.Stop();};
        Loaded+=(_,_)=>{ timer.Start(); Refresh(); };
        timer.Tick+=(_,_)=>Refresh();
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int key,ref int val,int size);
    void NativeStyle(object? sender, EventArgs e) {
        int dark=1;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle,20,ref dark,4);
    }
    void OnState(object? sender,EventArgs e) {
        if(Outer==null)return;
        if(compact && WindowState==WindowState.Maximized)WindowState=WindowState.Normal;
        Outer.Margin=new Thickness(WindowState==WindowState.Maximized ? SystemParameters.WindowResizeBorderThickness.Left+4:0);
    }
    async void Refresh() {
        if(running || closed)return;
        running=true;
        try {
            var reading=await Task.Run(source.Read);
            if(closed)return;
            data=reading;
            UpdateChoices();
            ShowData();
        } catch(Exception) {
            Status.Text="读取异常"; Dot.Fill=amber;
            Foot.Text="暂时无法读取，稍后自动重试";Foot.Foreground=amber;
            Time.Text="上次成功读取  "+(data==null?"—":Stamp(data.Clock));
        } finally {running=false;}
    }
    void UpdateChoices(){
        if(data==null || Scope.IsDropDownOpen)return;
        var sessions=data.Requests.Concat(data.Turns).Select(x=>x.Source).DistinctBy(x=>x.Id)
           .OrderBy(x=>x.IsAgent).ThenBy(x=>x.Label).ThenBy(x=>x.Code).ToList();
        var opts=new List<Option>{ new("","全部会话  ("+sessions.Count+")") };
        opts.AddRange(sessions.Select(x=>new Option(x.Id,x.Name)));
        if(selected!="" && !opts.Any(x=>x.Id==selected))
            opts.Add(choices.First(x=>x.Id==selected));
        if(opts.SequenceEqual(choices))return;
        changing=true;
        choices=opts;Scope.ItemsSource=choices;Scope.SelectedItem=choices.First(x=>x.Id==selected);
        changing=false;
    }
    void ScopeChanged(object sender,SelectionChangedEventArgs e) {
        if(changing || !ready || Scope.SelectedItem is not Option o)return;
        selected=o.Id;ShowData(true);
    }
    void ScopeClosed(object? sender, EventArgs e)=>UpdateChoices();
    void Filter(object sender,RoutedEventArgs e) {if(ready)ShowData(true);}
    void FocusRow(object sender,MouseButtonEventArgs e) {
        if(Table.SelectedItem is RequestRow row)
            Scope.SelectedItem=choices.FirstOrDefault(x=>x.Id==row.M.Source.Id);
    }
    static string Stamp(long t)=>DateTimeOffset.FromUnixTimeMilliseconds(t).LocalDateTime.ToString("HH:mm:ss");
    static string ShowRate(double? value)=>value?.ToString("F1",CultureInfo.InvariantCulture)??"—";
    static string Ago(long ms)=> ms switch {
        <4000=>"刚刚",<60000=>$"{ms/1000} 秒前",_=>$"{ms/60000} 分钟前"
    };
    sealed record RequestRow(Measure M) {
        public string When=>Stamp(M.At);
        public string Label=>M.Source.Name;
        public string Model=>M.Model;
        public string Output=>M.Output.ToString("N0");
        public string Duration=>M.Ms.HasValue ? (M.Ms.Value/1000d).ToString("N2")+" s":"—";
        public string Speed=>ShowRate(M.Rate);
        public string Hint=>Label+"\n"+Model+$"\n输入 {M.Input:N0}（缓存 {M.Cached:N0}）    输出 {M.Output:N0}（推理 {M.Thinking:N0}）"+
            (M.First.HasValue?$"\n首 Token 延迟 {M.First.Value/1000d:F2} 秒":"")+
            (!M.Ms.HasValue?"\n计时不完整或时长过短，未参与速度计算":"")+"\n双击仅查看此会话";
    }
    void ShowData(bool reset=false) {
        if(!ready || data==null)return;
        bool whole=Whole.IsChecked==true;
        int minutes=Short.IsChecked==true?5:Hour.IsChecked==true?60:15;
        long now=data.Clock, from=now-minutes*60000L;
        bool Within(Measure r)=>r.At>=from && r.At<=now && (selected=="" || selected==r.Source.Id);
        var turns=data.Turns.Where(Within).ToList();
        var rows=whole?turns:data.Requests.Where(Within).ToList();
        var last=rows.FirstOrDefault(x=>x.Ms.HasValue);
        var age=last==null?"":Ago(now-last.At);
        bool warning=data.Warnings.Count>0;
        Dot.Fill=warning?amber:light;
        Status.Text=warning?(compact?"读取受限":"部分数据不可用"):"监测中";
        Foot.Text=warning?string.Join("  ·  ",data.Warnings):"只读本机日志   ·   每 2 秒刷新   ·   "+(whole?"包含工具等待时间":"请求结束后更新测速");
        Foot.Foreground=warning?amber:grey;
        Time.Text="更新于  "+Stamp(data.Clock);
        LatestLabel.Text=whole?"最近全程速度":"最近生成速度";
        Age.Text=age;
        Speed.Text=SmallSpeed.Text=ShowRate(last?.Rate);
        Speed.ToolTip=SmallSpeed.ToolTip=last==null?"尚无有效计时":last.Source.Name+"\n"+Stamp(last.At)+"   ·   "+last.Model+$"\n{last.Output:N0} tokens  /  {last.Ms/1000d:F3} s";
        Average.Text=ShowRate(TokenPulse.Measure.Mean(rows));
        SmallLabel.Text=(whole?"全程":"生成")+"  ·  "+(age==""?"暂无数据":age);
        Spark.ToolTip=$"{Scope.SelectedItem}   ·   {minutes} 分钟\n平均 {Average.Text} tok/s";
        Output.Text=rows.Count==0?"—":rows.Sum(x=>x.Output).ToString("N0");
        OutputPanel.ToolTip="包含计时不完整的记录\n"+$"输入 {rows.Sum(x=>x.Input):N0}（缓存 {rows.Sum(x=>x.Cached):N0}）\n输出 {rows.Sum(x=>x.Output):N0}（推理 {rows.Sum(x=>x.Thinking):N0}）";
        Delay.Text=(turns.Average(x=>(double?)x.First)/1000)?.ToString("F2")??"—";
        string msg=whole?"时段内尚无已完成的回合":"时段内尚无请求，等待 Codex 输出";
        if(warning && rows.Count==0)msg="暂未获取记录，请检查本机 Codex 日志";
        else if(rows.Count>0)msg="暂无有效计时，可切换至全程速度";
        Chart.Update(rows,now,minutes,msg);
        Spark.Update(rows,now,minutes,msg);
        int valid=rows.Count(x=>x.Ms.HasValue);
        TableTitle.Text=whole?"已完成回合":"最近请求";
        DurationHead.Text=whole?"全程耗时":"生成耗时";
        Count.Text=$"{valid:N0} / {rows.Count:N0} 条有效计时";
        Count.ToolTip="有效计时用于平均速度与趋势图。未计时的记录仍计入累计输出。";
        Empty.Visibility=rows.Count==0?Visibility.Visible:Visibility.Collapsed;
        Empty.Text=msg;
        if(reset || !rows.SequenceEqual(displayed)){
            var scroll=FindScroll(Table);
            bool atTop=reset || (scroll?.VerticalOffset??0)==0;
            int old=(int)(scroll?.VerticalOffset??0);
            Measure? firstVisible=atTop?null:displayed.ElementAtOrDefault(old);
            displayed=rows;
            Table.ItemsSource=rows.Select(x=>new RequestRow(x)).ToList();
            if(scroll!=null) {
                int i=firstVisible==null?0:rows.IndexOf(firstVisible);
                scroll.ScrollToVerticalOffset(i<0?0:i);
            }
        }
    }
    static ScrollViewer? FindScroll(DependencyObject parent) {
        if(parent is ScrollViewer sv)return sv;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            if(FindScroll(VisualTreeHelper.GetChild(parent,i)) is {} hit)return hit;
        return null;
    }
    void Quit(object? sender,RoutedEventArgs? e)=>Close();
    void Minimize(object? sender,RoutedEventArgs? e)=>WindowState=WindowState.Minimized;
    void PinClick(object? sender,RoutedEventArgs? e) {
        Topmost=!Topmost;
        Pin.Foreground=Topmost?light:grey;Pin.Content=Topmost?"\uE77A":"\uE718";
        Pin.ToolTip=(Topmost?"取消置顶":"窗口置顶")+"  Ctrl+T";
    }
    void ToggleMini(object? sender,RoutedEventArgs? e) {
        compact=!compact;
        var vis=compact?Visibility.Collapsed:Visibility.Visible;
        TitleExt.Visibility=TitleLine.Visibility=HelpButton.Visibility=Dashboard.Visibility=vis;
        Compact.Visibility=compact?Visibility.Visible:Visibility.Collapsed;
        Dot.Margin=new Thickness(compact?12:0,0,0,0);
        Logo.Height=Logo.Width=compact?21:29;
        Caption.Margin=compact?new Thickness(12,0,6,0):new Thickness(18,0,9,0);
        TitleHeight.Height=new GridLength(compact?39:56);
        Mini.Content=compact?"\uE740":"\uEE49";
        Mini.ToolTip=(compact?"展开面板":"切换悬浮窗")+"  Ctrl+M";
        if(compact) {
            normalState=WindowState;
            if(WindowState!=WindowState.Normal) WindowState=WindowState.Normal;
            before=new Rect(Left,Top,ActualWidth,ActualHeight);
            ResizeMode=ResizeMode.CanMinimize;
            MinWidth=320;MinHeight=107;
            Width=340;Height=107;
            Left=before.Right-Width;
        }else{
            ResizeMode=ResizeMode.CanResize;
            MinWidth=728;MinHeight=568;
            Width=before.Width;Height=before.Height;Left=before.Left;Top=before.Top;WindowState=normalState;
        }
        ShowData();
    }
    void Help(object? sender,RoutedEventArgs? e) {
        MessageBox.Show(this,
            "生成速度    每次请求的输出 Token 数除以首段开始到末段结束的时间。包括推理与工具调用文本，排除首段之前和工具运行的等待。计时不足 0.5 秒或日志不完整时显示 —。\n\n"+
            "全程速度    每个已完成回合的输出 Token 数除以整个回合耗时，包含首次响应、工具执行与等待。两种模式都按照完成时间筛选。\n\n"+
            "平均速度    有效记录的总输出除以总耗时。多会话并行时，按各自耗时累加。虚线标出均值，曲线按时间分组，悬停可查看数值。\n\n"+
            "首 Token 延迟    使用所选时间内已完成回合的首次输出延迟均值。累计输出包含未能测速的记录。全部会话包含子任务。\n\n"+
            "双击表格行可筛选会话。Ctrl+M 切换悬浮窗，Ctrl+T 切换置顶。关闭窗口后停止监控。\n\n"+
            "数据源为本机 Codex 会话和事件日志。仅在请求结束后更新，计时为客户端估算。工具不会联网或上传记录。",
            "Codex Token 监控  ·  统计说明", MessageBoxButton.OK,MessageBoxImage.Information);
    }
    void OnKey(object sender,KeyEventArgs e) {
        if(e.Key==Key.F1){Help(null,null);e.Handled=true;}
        if(e.IsRepeat || Keyboard.Modifiers!=ModifierKeys.Control)return;
        if(e.Key==Key.M) {ToggleMini(null,null);e.Handled=true;}
        if(e.Key==Key.T) {PinClick(null,null);e.Handled=true;}
    }
}
