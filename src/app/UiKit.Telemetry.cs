using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace AntigravityGeminiDns {

 // The drop-down of the profile: the chosen name, and at its right a short detail with a coloured dot (the ping); every row of the list carries its own detail
 // («—» while it is not known). The detail comes from Detail(i) and can change while the list is open (RefreshDetails).
 // The line under the title. With a DotSource it shows a small status dot before a single line of text (the pair centred as one group); otherwise it is a plain label.
 internal sealed class ContextLabel:Label {
  public Func<Color> DotSource;
  const TextFormatFlags Flags=TextFormatFlags.Left|TextFormatFlags.Top|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine;
  protected override void OnPaint(PaintEventArgs e){
   Color dot=DotSource?.Invoke()??Color.Empty;var g=e.Graphics;
   if(dot==Color.Empty||string.IsNullOrEmpty(Text)||Text.Contains((char)10)){base.OnPaint(e);return;}
   float k=DeviceDpi/96f,dd=6*k,gap=7*k;
   int tw=TextRenderer.MeasureText(g,Text,Font,Size.Empty,Flags).Width,lh=TextRenderer.MeasureText(g,"Ag",Font,Size.Empty,Flags).Height;
   if(tw+dd+gap>Width){base.OnPaint(e);return;}
   float left=(Width-(dd+gap+tw))/2f;
   var old=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
   using(var b=new SolidBrush(dot))g.FillEllipse(b,left,(lh-dd)/2f+.5f*k,dd,dd);
   g.SmoothingMode=old;
   TextRenderer.DrawText(g,Text,Font,new Rectangle((int)Math.Round(left+dd+gap),0,tw+2,lh),ForeColor,Flags);
  }
 }

 internal sealed class MetricLabel:Label {
  public MetricLabel(){SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer,true);AccessibleRole=AccessibleRole.StaticText;TabStop=false;}
  protected override void OnTextChanged(EventArgs e){AccessibleName=Text;base.OnTextChanged(e);}
  // A caption always shows all of its words: the type gives way (down to 6.5 pt) before an ellipsis.
  protected override void OnPaint(PaintEventArgs e){
   using(var fit=Theme.Fit(e.Graphics,Text,Font.SizeInPoints,6.5f,ClientSize.Width))
    TextRenderer.DrawText(e.Graphics,Text,fit,ClientRectangle,ForeColor,(TextAlign==ContentAlignment.MiddleCenter?TextFormatFlags.HorizontalCenter:TextFormatFlags.Left)|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis);
  }
 }

 // What the selected profile's card shows: a row of small measured values (verdict, median, peak, TLS, responses, when), the median latency of the profile
 // over the last 30 minutes, and the spread of the answer times of its last measurement (min / average / max). Only real benchmark results reach it;
 // with none it says so. A chart without data says that it has none.
 internal sealed class TelemetryData {
  public string Verdict="",Hint="";public Color Dot=Color.Empty;public bool Stale;
  public bool HasMetrics;   // false: only the verdict chip and a hint line (no measurement yet, or nothing answered)
  public string Median="—",Peak="—",Tls="—",ResponsesValue="",ResponsesLabel="",AgeLabel="",AgeValue="",Age="";
  public string PeakLabel;public int SampleCount;
  public long MedianMs=-1,PeakMs=-1,TlsMs=-1;public double Availability=-1;   // the same figures as numbers: they pick the tint of each value
  public long[] Samples=new long[0];   // answer times of the last measurement, ms
  public (DateTime Utc,long Ms)[] Points=new (DateTime,long)[0];   // medians of this profile in the last 30 minutes
  public DateTime NowUtc=DateTime.UtcNow;
  public bool HasTrend;public int TrendPct;public long PrevMedianMs=-1;   // the median against the previous real measurement of this profile (real runs only); HasTrend=false: there is none to compare with
  public string Share="";   // successes / attempts as a percentage ("100 %"); empty when nothing was asked
 }

 internal sealed partial class ProfileTelemetry:Surface{
  public const int WindowMinutes=30;
  TelemetryData data=new TelemetryData();string summary="";long[] trend=new long[0];
  public ProfileTelemetry(){SetStyle(ControlStyles.Selectable,false);TabStop=false;Cursor=Cursors.Default;AccessibleRole=AccessibleRole.StaticText;}
  
  
  
  
  public void Show(TelemetryData d,string summary,long[] trend){
   data=d??new TelemetryData();this.summary=summary??"";this.trend=trend??new long[0];
   AccessibleName=this.summary;Text=this.summary;Invalidate();
  }

  // the scale: the smallest round number above the largest value
  internal static long NiceMax(long value){
   long[] steps={20,50,100,150,200,300,400,500,750,1000,1500,2000,3000,5000,10000};
   foreach(long step in steps)if(value*1.05<=step)return step;
   return (value/1000+1)*1000;
  }

  // The board: one surface of the card, three bands without boxes of their own, the spare height shared as air between them.
  //   status: the title with how old the measurement is at the right (and the half-hour trend between them, when there are three or more points);
  //   readout: four equal columns divided by hairlines: median, peak, TLS, responses; a value is tinted by the same limits as the benchmark table;
  //   spread: the answer times of the last measurement on a ruler from zero whose zones (good / so-so / slow) use those limits, the median marked on it.
  const TextFormatFlags One=TextFormatFlags.SingleLine|TextFormatFlags.NoPadding,Mid=TextFormatFlags.VerticalCenter|One|TextFormatFlags.EndEllipsis;
  const int TitleH=13,GridH=32,SpreadH=28;   // layout units: the least each band needs
  internal const int MinBoardUnits=TitleH+GridH+SpreadH+2*2;   // the least height (units) that holds the three bands with their smallest gaps
  static string Cap(string s)=>string.IsNullOrEmpty(s)?s:char.ToUpperInvariant(s[0])+s.Substring(1);
  internal static string LatencyLabel=>L.En?"Latency":"Задержка";
  static int TextW(Graphics g,string s,Font f)=>ValueUnitLayout.MeasureWidth(g,s,f);
  // a figure keeps most of the text colour and takes a part of its zone colour: readable first, meaningful second
  static Color Tinted(Color tone,bool stale)=>stale?Theme.Mix(Theme.Muted,tone,.4f):Theme.Mix(Theme.Text,tone,.55f);   // an earlier run keeps a quieter tint: it still says good or bad, but not "now"
  protected override void WndProc(ref Message m){if(m.Msg==0x84){m.Result=(IntPtr)(-1);return;}base.WndProc(ref m);}   // WM_NCHITTEST -> HTTRANSPARENT: the card under the board takes the mouse (hover, click, cursor)
  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;float k=K;g.SmoothingMode=SmoothingMode.AntiAlias;
   var d=data;
   if(!d.HasMetrics){PaintEmpty(g,k);return;}
   float title=TitleH*k,grid=GridH*k,spread=SpreadH*k;
   float gap=Math.Min(6*k,Math.Max(2*k,(Height-title-grid-spread)/3f));
   float top=Math.Min(4*k,Math.Max(0,(Height-(title+grid+spread+2*gap))/2f));
   PaintStatus(g,new RectangleF(0,top,Width,title),k);
   PaintReadout(g,new RectangleF(0,top+title+gap,Width,grid),k);
   PaintSpread(g,new RectangleF(0,top+title+gap+grid+gap,Width,spread),k);
  }
  // No numbers to show: a stopwatch tile, the verdict and what to do (the whole board is the link).
  void PaintEmpty(Graphics g,float k){
   var d=data;float tile=30*k,ty=Math.Max(0,(Math.Min(Height,58*k)-tile)/2f),ib=16*k;
   using(var p=Theme.Round(new RectangleF(0,ty,tile,tile),Theme.RadiusMd*k))using(var b=new SolidBrush(Theme.Soft))g.FillPath(b,p);
   Icons.Draw(g,IconKind.Stopwatch,new RectangleF((tile-ib)/2f,ty+(tile-ib)/2f,ib,ib),d.Dot!=Color.Empty?d.Dot:Theme.AccentHover);
   int left=(int)(tile+12*k),right=(int)(Width-22*k);
   using(var vf=Theme.PaintFont(9f,k,true))using(var hf=Theme.PaintFont(8f,k)){
    int vh=TextRenderer.MeasureText(g,"Ag",vf,Size.Empty,One).Height;
    var hint=new Rectangle(left,(int)(ty+tile/2f),Math.Max(1,right-left),(int)Math.Max(12*k,Height-ty-tile/2f));
    TextRenderer.DrawText(g,d.Verdict,vf,new Rectangle(left,(int)(ty+tile/2f-vh-1*k),Math.Max(1,right-left),vh),Theme.Text,One|TextFormatFlags.EndEllipsis);
    TextRenderer.DrawText(g,d.Hint,hf,hint,Theme.Muted,TextFormatFlags.Left|TextFormatFlags.Top|TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
   }
  }
  void PaintStatus(Graphics g,RectangleF r,float k){
   var d=data;float x=r.X;
   if(d.Dot!=Color.Empty){float dd=7*k;using(var b=new SolidBrush(d.Stale?Theme.Mix(d.Dot,Theme.Field,.45f):d.Dot))g.FillEllipse(b,x,r.Y+(r.Height-dd)/2f,dd,dd);x+=dd+7*k;}
   using(var vf=Theme.PaintFont(8.5f,k,true))using(var af=Theme.PaintFont(7.5f,k)){
    string age=d.Age??"";   // a measurement of an earlier run is told by its muted figures; the age says how old it is
    float edge=r.Right;
    int aw=Math.Min((int)(r.Width*.55f),TextW(g,age,af));
    TextRenderer.DrawText(g,age,af,new Rectangle((int)(edge-aw),(int)r.Y,aw,(int)r.Height),Theme.Muted,Mid|TextFormatFlags.Right);
    int titleRoom=Math.Max(1,(int)(edge-aw-x-8*k));
    string statusTitle=d.SampleCount>0?d.Verdict+" · n="+d.SampleCount:d.Verdict;
    if(d.SampleCount>0&&d.SampleCount<20){
     string suffix=L.En?" (small n)":" (малая выборка)";
     statusTitle=TextW(g,statusTitle+suffix,vf)<=titleRoom?statusTitle+suffix:"DoH · n="+d.SampleCount+suffix;
    }
    int vw=TextW(g,statusTitle,vf);
    TextRenderer.DrawText(g,statusTitle,vf,new Rectangle((int)x,(int)r.Y,Math.Min(vw+2,titleRoom),(int)r.Height),d.Stale?Theme.Muted:Theme.Text,Mid);
    // the trend of the last half hour, when there is one to draw, between the verdict and the age
    float sw=46*k,sx=edge-aw-10*k-sw;
    if(sx>x+vw+12*k)PaintSparkline(g,new RectangleF(sx,r.Y+3*k,sw,r.Height-6*k),k);
   }
  }
  void PaintSparkline(Graphics g,RectangleF r,float k){
   var pts=data.Points.Where(p=>(data.NowUtc-p.Utc).TotalMinutes<=WindowMinutes&&(data.NowUtc-p.Utc).TotalMinutes>=-1).OrderBy(p=>p.Utc).ToArray();
   if(pts.Length<3)return;   // two points are a stroke, not a trend
   long lo=pts.Min(p=>p.Ms),hi=Math.Max(lo+1,pts.Max(p=>p.Ms));
   var line=pts.Select(p=>{float t=(float)Math.Max(0,Math.Min(1,1-(data.NowUtc-p.Utc).TotalMinutes/WindowMinutes));return new PointF(r.X+t*r.Width,r.Bottom-(p.Ms-lo)*r.Height/(float)(hi-lo));}).ToArray();
   Color ink=data.Stale?Theme.Muted:Theme.AccentHover;
   using(var pen=new Pen(Color.FromArgb(200,ink),1.4f*k){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round})g.DrawLines(pen,line);
   float dot=4*k;var last=line[line.Length-1];using(var b=new SolidBrush(ink))g.FillEllipse(b,last.X-dot/2,last.Y-dot/2,dot,dot);
  }
  readonly struct Cell{public readonly string Label,Value,Extra;public readonly Color Tone,ExtraTone;public Cell(string label,string value,Color tone,string extra="",Color extraTone=default){Label=label;Value=value;Tone=tone;Extra=extra??"";ExtraTone=extraTone;}}
  internal readonly struct Seg{public readonly string Text;public readonly Font Font;public readonly Color Ink;public Seg(string text,Font font,Color ink){Text=text;Font=font;Ink=ink;}}
  readonly struct Zone{public readonly long From,To;public readonly Color Tone;public Zone(long from,long to,Color tone){From=from;To=to;Tone=tone;}}
  // «↓ 12 %» (faster than the previous measurement: green), «↑ 8 %» (slower: amber, red once the median itself is in the red zone), «→ 0 %» (the same)
  internal static string TrendText(int pct)=>pct<0?"↓ "+(-pct)+" %":pct>0?"↑ "+pct+" %":"→ 0 %";
  internal static Color TrendTone(int pct,long medianMs)=>pct<0?Theme.Green:pct>0?(Latency.Of(medianMs)==Theme.Red?Theme.Red:Theme.Amber):Theme.Muted;
  void PaintReadout(Graphics g,RectangleF r,float k){
   var d=data;
   var cells=new[]{
    new Cell(LatencyLabel,d.Median,d.MedianMs>=0?Latency.Of(d.MedianMs):Theme.Muted,d.HasTrend&&d.MedianMs>=0?TrendText(d.TrendPct):"",TrendTone(d.TrendPct,d.MedianMs)),
    new Cell(string.IsNullOrEmpty(d.PeakLabel)?"P95":d.PeakLabel,d.Peak,d.PeakMs>=0?Latency.Of(d.PeakMs):Theme.Muted),
    new Cell("TLS",d.Tls,d.TlsMs>=0?Latency.OfTls(d.TlsMs):Theme.Muted),
    new Cell(Cap(string.IsNullOrEmpty(d.ResponsesLabel)?(L.En?"responses":"ответов"):d.ResponsesLabel),d.ResponsesValue,d.Availability>=0?Latency.OfAvailability(d.Availability):Theme.Muted,d.Share,d.Availability>=0?Latency.OfAvailability(d.Availability):Theme.Muted)};
   float cw=r.Width/cells.Length,pad=12*k,labelH=10*k;
   using(var lf=Theme.PaintFont(7f,k))using(var ef=Theme.PaintFont(7.5f,k))
   for(int i=0;i<cells.Length;i++){
    float cx=r.X+i*cw,x=cx+(i==0?0:pad),w=cw-(i==0?0:pad)-3*k;
    if(i>0)using(var pen=new Pen(Theme.Divider,k))g.DrawLine(pen,cx,r.Y+1*k,cx,r.Bottom-1*k);
    TextRenderer.DrawText(g,cells[i].Label,lf,Rectangle.Round(new RectangleF(x,r.Y,w,labelH)),Theme.Muted,Mid);
    var (n,un)=ValueUnitLayout.Split(cells[i].Value);string full=n+(un.Length>0?" "+un:"");
    // the small figure beside the value (trend, share) is dropped, never squeezed in over the value, when the column is too narrow for both
    float ew=cells[i].Extra.Length>0?TextW(g,cells[i].Extra,ef)+6*k:0;
    Font fit=Theme.Fit(g,full,11.5f,8f,(int)Math.Max(1,w-ew),out float fittedPt,true,scale:k);
    if(ew>0&&fittedPt<10f){fit.Dispose();ew=0;fit=Theme.Fit(g,full,11.5f,8f,(int)w,out fittedPt,true,scale:k);}
    using(fit){
     int fh=TextRenderer.MeasureText(g,"0",fit,Size.Empty,One).Height;
     float vy=r.Bottom-fh;
     Font uf=un.Length>0?Theme.PaintFont(Math.Max(6.5f,fittedPt*.72f),k):null;
     try{
      float end=ValueUnitLayout.DrawLeft(g,n,un,fit,uf,x,vy,fh,Tinted(cells[i].Tone,d.Stale),Theme.Muted,k,(int)w);
      if(ew>0){int eh=TextRenderer.MeasureText(g,"0",ef,Size.Empty,One).Height;Color tone=cells[i].ExtraTone;TextRenderer.DrawText(g,cells[i].Extra,ef,new Rectangle((int)(end+6*k),(int)(vy+fh-eh-fh*.1f),(int)Math.Max(1,x+w-end-6*k),eh),d.Stale?Theme.Mix(Theme.Muted,tone,.4f):Theme.Mix(Theme.Muted,tone,.85f),One);}
     }finally{uf?.Dispose();}
    }
   }
  }
  // The spread on a ruler from zero: its zones are the limits of Latency (green, amber, red); the part up to the median is bright, the rest quiet, each answer a tick,
  // the median a white mark. Under the ruler three numbers stand on three fixed anchors (left edge, middle of the card, right edge): they cannot meet.
  static void FillZones(Graphics g,RectangleF track,long max,long from,long to,float amount){
   var zones=new[]{new Zone(0,Latency.GoodBelowMs,Theme.Green),new Zone(Latency.GoodBelowMs,Latency.SlowFromMs,Theme.Amber),new Zone(Latency.SlowFromMs,long.MaxValue,Theme.Red)};
   foreach(var z in zones){
    long a=Math.Max(from,z.From),b=Math.Min(to,z.To);if(b<=a)continue;
    float x0=track.X+track.Width*Math.Min(1f,a/(float)max),x1=track.X+track.Width*Math.Min(1f,b/(float)max);
    using(var br=new SolidBrush(Theme.Mix(Theme.Field,z.Tone,amount)))g.FillRectangle(br,x0,track.Y,Math.Max(0,x1-x0),track.Height);
   }
  }
  // "min 38 мс" · "медиана 57 мс" · "max 296 мс" as pieces; variant 0 spells it out, 1 shortens the middle word, 2 leaves the units out, 3 keeps only figures (never needed in practice)
  static Seg[][] SpreadLabels(Font sf,Font nf,long lo,long med,long hi,bool stale,int variant){
   string ms=L.En?" ms":" мс",mid=variant>=1?(L.En?"med ":"мед. "):(L.En?"median ":"медиана ");
   Seg[] Label(string word,long v){var list=new List<Seg>();if(word.Length>0)list.Add(new Seg(word,sf,Theme.Muted));list.Add(new Seg(v.ToString(),nf,Tinted(Latency.Of(v),stale)));if(variant<2)list.Add(new Seg(ms,sf,Theme.Muted));return list.ToArray();}
   return new[]{Label("min ",lo),Label(variant>=3?"":mid,med),Label("max ",hi)};
  }
  static int LabelW(Graphics g,Seg[] parts){int sum=0;foreach(var p in parts)sum+=TextW(g,p.Text,p.Font);return sum;}
  // The three labels' rectangles (x relative to the band, width in px) inside a band of this width: the left one at the left edge, the middle one centred on the band,
  // the right one at the right edge. The first variant in which neighbours keep a gap is used; the painter uses the same code.

  static RectangleF[] SpreadLabelRects(Graphics g,float width,float k,long lo,long med,long hi,bool stale,out int variant){
   using(var sf=Theme.PaintFont(7f,k))using(var nf=Theme.PaintFont(7.5f,k,true)){
    float gap=8*k;variant=3;RectangleF[] rects=null;
    for(int v=0;v<=3;v++){
     var p=SpreadLabels(sf,nf,lo,med,hi,stale,v);float w1=LabelW(g,p[0]),w2=LabelW(g,p[1]),w3=LabelW(g,p[2]);
     rects=new[]{new RectangleF(0,0,w1,1),new RectangleF(width/2f-w2/2f,0,w2,1),new RectangleF(width-w3,0,w3,1)};
     variant=v;
     if(rects[0].Right+gap<=rects[1].Left&&rects[1].Right+gap<=rects[2].Left)break;
    }
    return rects;
   }
  }
  void PaintSpread(Graphics g,RectangleF r,float k){
   var s=data.Samples;bool stale=data.Stale;
   using(var sf=Theme.PaintFont(7f,k))using(var nf=Theme.PaintFont(7.5f,k,true)){
    float rowH=11*k;
    if(s.Length<2){   // nothing to draw a ruler of: the caption and what is known
     string caption=L.En?"spread":"разброс";int capW=TextW(g,caption,sf);float ry=r.Y+(r.Height-rowH)/2f;
     TextRenderer.DrawText(g,caption,sf,Rectangle.Round(new RectangleF(r.X,ry,capW+2,rowH)),Theme.Muted,Mid);
     var legend=new Rectangle((int)(r.X+capW+12*k),(int)ry,(int)Math.Max(1,r.Width-capW-12*k),(int)rowH);
     string single=s.Length==0?(L.En?"no answer times":"нет времён ответа"):(L.En?"one sample · ":"один ответ · ")+s[0]+(L.En?" ms":" мс");
     TextRenderer.DrawText(g,single,sf,legend,Theme.Muted,Mid|TextFormatFlags.Right);
     return;
    }
    var ordered=s.OrderBy(v=>v).ToArray();long lo=ordered[0],hi=ordered[ordered.Length-1],med=ordered[(ordered.Length-1)/2],max=NiceMax(hi);
    // the numbers under the ruler
    float labY=r.Bottom-rowH;
    var rects=SpreadLabelRects(g,r.Width,k,lo,med,hi,stale,out int variant);
    var parts=SpreadLabels(sf,nf,lo,med,hi,stale,variant);
    for(int i=0;i<3;i++){float px=r.X+rects[i].X;foreach(var p in parts[i]){int pw=TextW(g,p.Text,p.Font);TextRenderer.DrawText(g,p.Text,p.Font,new Rectangle((int)Math.Round(px),(int)labY,pw+2,(int)rowH),p.Ink,One|TextFormatFlags.VerticalCenter);px+=pw;}}
    // the ruler
    float cy=r.Y+(r.Height-rowH)/2f;
    var track=new RectangleF(r.X,cy-2.5f*k,r.Width,5*k);
    float X(long v)=>track.X+track.Width*Math.Min(1f,v/(float)max);
    var save=g.Save();
    using(var clip=Theme.Round(track,track.Height/2f)){
     g.SetClip(clip,CombineMode.Intersect);
     FillZones(g,track,max,0,max,stale?.10f:.20f);
     var bright=RectangleF.FromLTRB(track.X,track.Y,Math.Max(X(med),track.X+track.Height),track.Bottom);
     using(var rp=Theme.Round(bright,track.Height/2f)){g.SetClip(rp,CombineMode.Intersect);FillZones(g,track,max,0,max,stale?.38f:.85f);}
    }
    g.Restore(save);
    foreach(long v in s){float x=X(v);using(var pen=new Pen(Color.FromArgb(stale?120:200,stale?Theme.Muted:Theme.Mix(Latency.Of(v),Color.White,.35f)),1.2f*k){StartCap=LineCap.Round,EndCap=LineCap.Round})g.DrawLine(pen,x,cy-4f*k,x,cy+4f*k);}
    float ad=9*k,ax=X(med);
    using(var b=new SolidBrush(Theme.Field))g.FillEllipse(b,ax-ad/2-1.5f*k,cy-ad/2-1.5f*k,ad+3*k,ad+3*k);
    using(var b=new SolidBrush(stale?Theme.Mix(Theme.Muted,Color.White,.65f):Color.White))g.FillEllipse(b,ax-ad/2,cy-ad/2,ad,ad);
   }
  }
 }
}
