using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TokenPulse;
using System.Reflection;
class RenderApp {
    [STAThread]
    static int Main(string[] args){
        var app=new Application();
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        int code=0;
        try {
            var win=new MainWindow();
            win.WindowStartupLocation=WindowStartupLocation.Manual;
            win.Left=-11000; win.Top=-12000;
            win.ShowInTaskbar=false; win.ShowActivated=false;
            win.Show();
            void Run(int ms=120){
                var frame=new DispatcherFrame();
                var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(ms)};
                timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame);
                win.UpdateLayout();
            }
            void Save(string name) {
                Run();
                var visual=(FrameworkElement)win.Content;
                var bm=new RenderTargetBitmap((int)visual.ActualWidth,(int)visual.ActualHeight,96,96,PixelFormats.Pbgra32);
                bm.Render(visual);var png=new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bm));
                using var output=File.Create("work/"+name+".png");png.Save(output);
            }
            T Get<T>(string name) where T:FrameworkElement=>(T)win.FindName(name);
            string Txt(string name)=> Get<TextBlock>(name).Text;
            void Click(string name)=>Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Assert(bool ok,string text){ if(!ok) throw new Exception("FAIL "+text); Console.WriteLine("OK "+text); }
            for(int r=0;r<60 && Txt("Time")=="";r++) Run(100);
            Console.WriteLine(Txt("Status")+" "+Txt("Time")+" "+Txt("Count")+" "+Txt("Speed")+" "+Txt("Average"));
            if(args.Contains("empty")){
                Save("empty");Assert(Txt("Speed")=="—"&&Txt("Average")=="—","missing logs");win.Close();return 0;
            }
            Save("dashboard");
            string clock=Txt("Time");
            var scope=Get<ComboBox>("Scope");
            var table=Get<ListBox>("Table");
            Assert(scope.Items.Count>1 && table.Items.Count>0,"local data loaded");
            Assert(Txt("Average")!="—" && Txt("Speed")!="—","current and mean speed");
            var visible=(ScrollViewer)VisualTreeHelper.GetChild(table,0);
            Assert(visible.ScrollableHeight>0,"table scroll range");
            visible.ScrollToVerticalOffset(6); Run();
            Assert(visible.VerticalOffset>0,"table scroll");
            visible.ScrollToTop();Run();
            Click("Mini"); Save("compact"); Click("Mini"); Run();
            int first=table.Items.Count;
            Get<RadioButton>("Hour").IsChecked=true; Run();
            Assert(table.Items.Count>=first,"one hour");
            Get<RadioButton>("Short").IsChecked=true;Run();
            Assert(table.Items.Count<=first,"five minutes");
            Get<RadioButton>("Hour").IsChecked=true;
            scope.SelectedIndex=1; Run();Assert(scope.SelectedIndex==1,"filter one");
            scope.SelectedIndex=0;Run();Assert(scope.SelectedIndex==0,"filter all");
            Get<RadioButton>("Whole").IsChecked=true;Run();
            Assert(Txt("TableTitle")=="已完成回合" && table.Items.Count>0,"whole turns");
            win.Width=728;win.Height=568; Save("small");
            Click("Pin"); Assert(win.Topmost,"pin");Click("Pin");Assert(!win.Topmost,"unpin");
            Click("Mini");Save("mini"); Assert(win.ActualHeight<120,"compact");
            Click("Mini"); Run();Assert(win.ActualHeight>500,"restore");
            Run(2200); Assert(clock!=Txt("Time"),"timer refreshed");
            win.Close();
        }catch(Exception e) {Console.WriteLine(e.ToString());code=1;}
        app.Shutdown();
        return code;
    }
}
