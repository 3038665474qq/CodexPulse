using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Globalization;

namespace TokenPulse;

public sealed class Trend : FrameworkElement
{
    static SolidColorBrush Brush(uint color) {
        var b=new SolidColorBrush(Color.FromRgb((byte)(color>>16),(byte)(color>>8),(byte)color));
        b.Freeze(); return b;
    }
    static readonly SolidColorBrush dim=Brush(0x8F9FB3), mint=Brush(0x53E3B9), grid=Brush(0x293342),
        ink=Brush(0x141a23), highlight=Brush(0x273547), white=Brush(0xe1eaf3);
    static readonly Pen axis=new(grid,1), line=new(mint,2) {LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
    static readonly Typeface face=new("Segoe UI, Microsoft YaHei UI");
    static readonly LinearGradientBrush fill=new(Color.FromArgb(64,43,224,173),Color.FromArgb(2,43,224,173),90);
    record Bucket(long At,double Rate,int Items,long Output);
    Bucket[] samples=[];
    long begin,span;
    double? mean;
    double? hover;
    string hint="正在读取…";
    public bool Tiny {get;set;}
    internal void Update(IReadOnlyList<Measure> data,long now,int minutes,string empty)
    {
        span=minutes*60000L;begin=now-span;hint=empty;
        mean=TokenPulse.Measure.Mean(data);
        long step=span/(Tiny?34:90);
        samples=data.Where(x=>x.Rate.HasValue).GroupBy(x=>x.At/step).OrderBy(g=>g.Key)
           .Select(g=>new Bucket((long)g.Average(x=>(double)x.At),TokenPulse.Measure.Mean(g)!.Value,g.Count(),g.Sum(x=>x.Output))).ToArray();
        InvalidateVisual();
    }
    protected override void OnMouseMove(MouseEventArgs e) {
        if(Tiny)return; hover=e.GetPosition(this).X; InvalidateVisual();
    }
    protected override void OnMouseLeave(MouseEventArgs e){ hover=null; InvalidateVisual(); }
    protected override void OnRender(DrawingContext d)
    {
        double w=ActualWidth,h=ActualHeight,scale=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if(w<60 || h<30)return;
        d.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,w,h));
        void Label(string s,double x,double y,Brush color,double size=11,double anchor=0) {
            var tx=new FormattedText(s,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,face,size,color,scale);
            d.DrawText(tx,new Point(x-anchor*tx.Width,y-tx.Height/2));
        }
        double x0=Tiny?5:34,x1=w-(Tiny?6:9),y0=Tiny?5:10,y1=h-(Tiny?6:27);
        if(x1<=x0 || y1<=y0)return;
        double highest=samples.Length>0?samples.Max(x=>x.Rate):60;
        double grain=highest<=15?1:highest<=32?2:highest<=150?5:highest<=400?10:50;
        int levels=4;
        var top=Math.Max(grain*levels,Math.Ceiling(highest*1.06/(grain*levels))*grain*levels);
        double ToY(double v)=>y1-(y1-y0)*v/top;
        Point Pt(Bucket b)=>new(x0+(x1-x0)*(b.At-begin)/Math.Max(1,span),ToY(b.Rate));
        if(!Tiny) {
            for(int i=0;i<=levels;i++){
                double v=top*i/levels, y=Math.Round(ToY(v))+.5;
                d.DrawLine(axis,new Point(x0,y),new Point(x1,y));
                Label(v.ToString("0"),x0-10,y,dim,11,1);
            }
            int ticks=span==900000?5:span==3600000?6:5;
            for(int i=0;i<=ticks;i++) {
                var time=DateTimeOffset.FromUnixTimeMilliseconds(begin+span*i/ticks).LocalDateTime;
                Label(i==ticks?"现在":time.ToString("HH:mm"), i==ticks?x1:x0+(x1-x0)*i/ticks,h-8,dim,11,i==0?0:i==ticks?1:.5);
            }
        }
        if(samples.Length==0){
            Label(Tiny?"暂无计时":hint,(x0+x1)/2,(y0+y1)/2,dim,Tiny?10:12,.5); return;
        }
        if(mean!=null && !Tiny) {
            var dash=new Pen(Brush(0x587E82),1){DashStyle=new DashStyle([4,5],0)};
            d.DrawLine(dash,new Point(x0,ToY(mean.Value)),new Point(x1,ToY(mean.Value)));
        }
        for(int f=0;f<samples.Length;) {
            int e=f;
            while(e+1<samples.Length && samples[e+1].At-samples[e].At<=span/(Tiny?6:15))e++;
            Point a=Pt(samples[f]),b=Pt(samples[e]);
            if(f!=e) {
                for(int pass=0;pass<=1;pass++){
                    var geometry=new StreamGeometry();
                    using(var ctx=geometry.Open()){
                        ctx.BeginFigure(a,pass==0,pass==0);
                        for(int i=f+1;i<=e;i++){
                            Point prev=Pt(samples[i-1]),p=Pt(samples[i]);
                            double dx=(p.X-prev.X)*.36;
                            ctx.BezierTo(new Point(prev.X+dx,prev.Y),new Point(p.X-dx,p.Y),p,true,true);
                        }
                        if(pass==0){ctx.LineTo(new(b.X,y1),false,false);ctx.LineTo(new(a.X,y1),false,false);}
                    }
                    d.DrawGeometry(pass==0?fill:null,pass==0?null:line,geometry);
                }
            }
            if(f==e || (!Tiny && samples.Length<=16))
                for(int i=f;i<=e;i++)d.DrawEllipse(mint,new Pen(ink,1),Pt(samples[i]),3.5,3.5);
            f=e+1;
        }
        var dot=Pt(samples[^1]);
        d.DrawEllipse(new SolidColorBrush(Color.FromArgb(43,83,227,185)),null,dot,Tiny?5:8,Tiny?5:8);
        d.DrawEllipse(mint,new Pen(ink,1.3),dot,Tiny?3:4.5,Tiny?3:4.5);
        if(!Tiny && hover is double mouse) {
            var pick=samples.MinBy(s=>Math.Abs(Pt(s).X-mouse))!;
            var pos=Pt(pick);
            if(Math.Abs(pos.X-mouse)>Math.Max(25,w/20))return;
            d.DrawLine(new Pen(dim,.8),new Point(pos.X,y0),new Point(pos.X,y1));
            d.DrawEllipse(mint,new Pen(ink,1.5),pos,4.5,4.5);
            double left=pos.X+181<w?pos.X+10:pos.X-181;
            double up=Math.Max(1,Math.Min(h-71,pos.Y-32));
            d.DrawRoundedRectangle(highlight,new Pen(Brush(0x3B4D62),1),new Rect(left,up,170,65),8,8);
            string clock=DateTimeOffset.FromUnixTimeMilliseconds(pick.At).LocalDateTime.ToString("HH:mm:ss");
            Label(clock+"   ·   "+pick.Items+" 条样本",left+11,up+13,white,11);
            Label($"{pick.Rate:F1} tokens/s",left+11,up+31,mint,14);
            Label($"输出  {pick.Output:N0} tokens",left+11,up+50,white,11);
        }
    }
}
