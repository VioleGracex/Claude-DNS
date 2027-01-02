using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;

namespace AntigravityGeminiDns {

 public static class Branding {
  [DllImport("user32.dll")]static extern bool DestroyIcon(IntPtr h);
  public static void DrawLogo(Graphics g,float x,float y,float s,bool active)=>DrawLogo(g,x,y,s,active?1f:0f,-1f);
  // act: 0 = off (grey) .. 1 = on (colour). orbit >= 0: angle of the satellite that runs along the orbit while an operation is in progress.
  // px: the size the mark is finally shown at (a supersampled render draws at s = px * factor); stroke weights follow px so small icons stay legible.
  public static void DrawLogo(Graphics g,float x,float y,float s,float act,float orbit,float px=0,bool tileVisible=true){
   if(s<=0)return;if(px<=0)px=s;
   var saved=g.Save();g.SmoothingMode=SmoothingMode.AntiAlias;g.PixelOffsetMode=PixelOffsetMode.HighQuality;
   act=Math.Clamp(act,0f,1f);
   var tile=new RectangleF(x+s*.03f,y+s*.03f,s*.94f,s*.94f);
   if(tileVisible)using(var path=Theme.Round(tile,s*.22f))
   using(var fill=new LinearGradientBrush(tile,Color.FromArgb(24,28,44),Color.FromArgb(10,12,20),90f)){
    g.FillPath(fill,path);using(var pen=new Pen(Theme.Mix(Color.FromArgb(52,60,82),Color.FromArgb(90,155,245),act*.45f),Math.Max(.8f,s/128)))g.DrawPath(pen,path);
   }
   // AI DNS unified mark in 224-unit space: protective DNS shield + dual-tone Claude coral & Antigravity cyan AI spark + orbit.
   g.TranslateTransform(x+s/2,y+s/2);g.ScaleTransform(s*.82f/256,s*.82f/256);g.TranslateTransform(-112,-112);
   bool micro=px<=20;
   Color cCoral=Theme.Mix(Color.FromArgb(132,138,152),Color.FromArgb(236,122,86),act);
   Color cCyan=Theme.Mix(Color.FromArgb(110,118,136),Color.FromArgb(72,172,255),act);
   Color cCore=Theme.Mix(Color.FromArgb(182,188,200),Color.White,act);

   // Outer DNS shield silhouette
   using(var shield=new GraphicsPath()){
    shield.AddBezier(112,24,142,38,172,42,190,44);
    shield.AddBezier(190,44,190,118,162,166,112,198);
    shield.AddBezier(112,198,62,166,34,118,34,44);
    shield.AddBezier(34,44,52,42,82,38,112,24);
    shield.CloseFigure();
    using(var sFill=new LinearGradientBrush(new PointF(34,24),new PointF(190,198),Color.FromArgb(micro?42:28,cCyan),Color.FromArgb(micro?42:24,cCoral)))
    using(var sPen=new Pen(new LinearGradientBrush(new PointF(34,24),new PointF(190,198),cCyan,cCoral),micro?14f:9.5f){LineJoin=LineJoin.Round}){
     g.FillPath(sFill,shield);
     g.DrawPath(sPen,shield);
    }
   }

   // Interwoven AI orbit ring
   if(!micro){
    using(var ring=new GraphicsPath()){
     ring.AddEllipse(-72,-24,144,48);
     using(var mx=new Matrix()){mx.Rotate(-22);mx.Translate(112,110,MatrixOrder.Append);ring.Transform(mx);}
     using(var rGrad=new LinearGradientBrush(new PointF(40,86),new PointF(184,134),cCoral,cCyan))
     using(var rPen=new Pen(rGrad,7.5f))g.DrawPath(rPen,ring);
    }
   }

   // Central 4-point AI spark / star
   float sp=micro?52f:46f,inR=micro?16f:13f;
   using(var spark=new GraphicsPath()){
    spark.AddPolygon(new[]{
     new PointF(112,110-sp),
     new PointF(112+inR,110-inR),
     new PointF(112+sp,110),
     new PointF(112+inR,110+inR),
     new PointF(112,110+sp),
     new PointF(112-inR,110+inR),
     new PointF(112-sp,110),
     new PointF(112-inR,110-inR)
    });
    using(var spBrush=new LinearGradientBrush(new PointF(112-sp,110-sp),new PointF(112+sp,110+sp),cCore,Theme.Mix(cCore,cCoral,act*.35f)))
     g.FillPath(spBrush,spark);
   }

   if(!micro&&orbit>=0){
    double a=orbit;
    float ox=(float)(72*Math.Cos(a)),oy=(float)(24*Math.Sin(a));
    var moving=g.Save();g.TranslateTransform(112,110);g.RotateTransform(-22);
    using(var dot=new SolidBrush(cCoral))g.FillEllipse(dot,ox-7.5f,oy-7.5f,15f,15f);
    g.Restore(moving);
   }
   g.Restore(saved);
  }

  // The Telegram mark for the contact rows: a blue disc with the white paper plane.
  public static void DrawTelegram(Graphics g,RectangleF r){
   if(r.Width<=0||r.Height<=0)return;
   var old=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
   using(var br=new LinearGradientBrush(r,Color.FromArgb(55,174,226),Color.FromArgb(30,150,200),LinearGradientMode.Vertical))g.FillEllipse(br,r);
   PointF P(float x,float y)=>new PointF(r.X+r.Width*x,r.Y+r.Height*y);
   using(var plane=new GraphicsPath()){
    plane.AddPolygon(new[]{P(.225f,.49f),P(.735f,.285f),P(.655f,.715f),P(.505f,.6f),P(.425f,.675f),P(.415f,.55f),P(.66f,.355f),P(.37f,.525f)});
    using(var w=new SolidBrush(Color.White))g.FillPath(w,plane);
   }
   using(var fold=new SolidBrush(Color.FromArgb(200,222,240)))g.FillPolygon(fold,new[]{P(.415f,.55f),P(.425f,.675f),P(.505f,.6f)});
   g.SmoothingMode=old;
  }
  // Small sizes are drawn four times larger and reduced with a bicubic filter: thin strokes and the round ends come out clean instead of stair-stepped.
  public static Bitmap Render(int size,bool active)=>Render(size,active?1f:0f,-1f);
  public static Bitmap Render(int size,float act,float orbit){
   int f=size<=64?4:size<=160?2:1;
   var b=new Bitmap(size,size,PixelFormat.Format32bppArgb);
   using(var big=new Bitmap(size*f,size*f,PixelFormat.Format32bppPArgb)){
    using(var g=Graphics.FromImage(big)){g.Clear(Color.Transparent);DrawLogo(g,0,0,size*f,act,orbit,size);}
    using(var g=Graphics.FromImage(b)){g.Clear(Color.Transparent);g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=PixelOffsetMode.HighQuality;g.CompositingQuality=CompositingQuality.HighQuality;
     using(var ia=new ImageAttributes()){ia.SetWrapMode(WrapMode.TileFlipXY);g.DrawImage(big,new Rectangle(0,0,size,size),0,0,big.Width,big.Height,GraphicsUnit.Pixel,ia);}}
   }
   return b;
  }
  public static Icon ToIcon(int size,bool active){
   using(var b=Render(size,active)){IntPtr h=b.GetHicon();try{return (Icon)Icon.FromHandle(h).Clone();}finally{DestroyIcon(h);}}
  }
  // Every size Windows asks for at 100-200 % scaling (title bar, taskbar, Alt+Tab, Explorer), so it never has to stretch a neighbour.
  public static readonly int[] IconSizes={16,20,24,32,40,48,64,256};
  // The window icon: one Icon with all sizes, Windows picks the right one for each place.
  public static Icon IconSet(bool active){using(var ms=new MemoryStream(IcoBytes(active)))return new Icon(ms);}
  // ICO file: 32-bit DIB frames up to 64 px (read by every Windows API), PNG for 256 px.
  public static byte[] IcoBytes(bool active=true){
   var frames=new List<byte[]>();
   foreach(int sz in IconSizes)using(var b=Render(sz,active)){
    if(sz>=256){using(var ms=new MemoryStream()){b.Save(ms,ImageFormat.Png);frames.Add(ms.ToArray());}continue;}
    frames.Add(Dib(b));
   }
   using(var o=new MemoryStream())using(var w=new BinaryWriter(o)){
    w.Write((short)0);w.Write((short)1);w.Write((short)IconSizes.Length);int offset=6+16*IconSizes.Length;
    for(int i=0;i<IconSizes.Length;i++){int sz=IconSizes[i];w.Write((byte)(sz>=256?0:sz));w.Write((byte)(sz>=256?0:sz));w.Write((byte)0);w.Write((byte)0);w.Write((short)1);w.Write((short)32);w.Write(frames[i].Length);w.Write(offset);offset+=frames[i].Length;}
    foreach(var p in frames)w.Write(p);
    w.Flush();return o.ToArray();
   }
  }
  static byte[] Dib(Bitmap b){
   int n=b.Width,maskStride=(n+31)/32*4;
   using(var o=new MemoryStream())using(var w=new BinaryWriter(o)){
    w.Write(40);w.Write(n);w.Write(n*2);w.Write((short)1);w.Write((short)32);w.Write(0);w.Write(n*n*4+maskStride*n);w.Write(0);w.Write(0);w.Write(0);w.Write(0);
    var data=b.LockBits(new Rectangle(0,0,n,n),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
    try{var row=new byte[n*4];for(int yy=n-1;yy>=0;yy--){Marshal.Copy(IntPtr.Add(data.Scan0,yy*data.Stride),row,0,row.Length);w.Write(row);}}
    finally{b.UnlockBits(data);}
    w.Write(new byte[maskStride*n]);   // AND mask unused: the alpha channel carries the shape
    w.Flush();return o.ToArray();
   }
  }
 }

 internal enum LogoBadge{None,Off,Applied,Verified,Warning,Error}

 internal sealed partial class LogoBox:Surface{
  readonly Anim act;bool spinning;float angle;long last;LogoBadge badge=LogoBadge.None;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public LogoBadge Badge{get=>badge;set{if(badge!=value){badge=value;Invalidate();}}}

  public LogoBox(){act=new Anim(this,0f,Theme.StatusMs);}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool Active{get=>act.Target>0.5f;set=>act.To(value?1f:0f);}
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool Spinning{get=>spinning;set{if(spinning==value)return;spinning=value;if(value&&Motion.Enabled){last=Stopwatch.GetTimestamp();Motion.Run(Spin);}Invalidate();}}
  bool Spin(){
   if(IsDisposed||!spinning||!Visible||FindForm()?.WindowState==FormWindowState.Minimized){Invalidate();return false;}
   long now=Stopwatch.GetTimestamp();angle+=(float)((now-last)*Math.PI*2/1.5/Stopwatch.Frequency);last=now;
   if(angle>Math.PI*2)angle-=(float)(Math.PI*2);
   Invalidate();return true;
  }
  protected override void OnVisibleChanged(EventArgs e){base.OnVisibleChanged(e);if(Visible&&spinning&&Motion.Enabled){last=Stopwatch.GetTimestamp();Motion.Run(Spin);}}
  protected override void OnPaint(PaintEventArgs e){
   int sz=Math.Min(Width,Height);if(sz<=0)return;
   float o=spinning?(Motion.Enabled?angle:2.3f):-1f;
   int pad=badge==LogoBadge.None?0:Math.Max(2,(int)Math.Round(sz*0.07f));
   int markSz=Math.Max(1,sz-pad);
   int ox=(Width-sz)/2,oy=(Height-sz)/2;
   if(markSz>=80){Branding.DrawLogo(e.Graphics,ox,oy,markSz,act.Value,o);}
   else{
    // small marks (header, info card, compact hero) go through the supersampled render, drawn 1:1
    using(var b=Branding.Render(markSz,act.Value,o)){var g=e.Graphics;g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;g.DrawImage(b,new Rectangle(ox,oy,markSz,markSz));}
   }
   if(badge!=LogoBadge.None){
    var g=e.Graphics;var sm=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
    float d=Math.Max(14f,sz*0.30f);
    float bx=ox+sz-d-1f,by=oy+sz-d-1f;
    Color fill=badge switch{
     LogoBadge.Verified=>Theme.GreenSolid,
     LogoBadge.Applied=>Theme.Accent,
     LogoBadge.Warning=>Theme.AmberSolid,
     LogoBadge.Error=>Theme.Danger,
     _=>Theme.Raised
    };
    Color rim=badge==LogoBadge.Off?Theme.BorderStrong:Theme.Mix(fill,Color.White,.25f);
    using(var cut=new SolidBrush(Theme.Card))g.FillEllipse(cut,bx-2f,by-2f,d+4f,d+4f);
    using(var br=new SolidBrush(fill))g.FillEllipse(br,bx,by,d,d);
    using(var pen=new Pen(rim,1f))g.DrawEllipse(pen,bx,by,d,d);
    float cx=bx+d/2f,cy=by+d/2f,u=d/16f;
    Color glyph=badge==LogoBadge.Off?Theme.Muted:Color.White;
    using(var gp=new Pen(glyph,Math.Max(1.4f,d*0.11f)){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}){
     if(badge==LogoBadge.Verified){
      g.DrawLines(gp,new[]{new PointF(cx-3.4f*u,cy+0.2f*u),new PointF(cx-0.8f*u,cy+2.8f*u),new PointF(cx+3.6f*u,cy-2.4f*u)});
     }else if(badge==LogoBadge.Applied){
      using(var dot=new SolidBrush(glyph))g.FillEllipse(dot,cx-2.4f*u,cy-2.4f*u,4.8f*u,4.8f*u);
     }else if(badge==LogoBadge.Warning){
      g.DrawLine(gp,cx,cy-3.4f*u,cx,cy+0.8f*u);
      using(var dot=new SolidBrush(glyph))g.FillEllipse(dot,cx-1.05f*u,cy+2.4f*u,2.1f*u,2.1f*u);
     }else if(badge==LogoBadge.Error){
      g.DrawLine(gp,cx-2.6f*u,cy-2.6f*u,cx+2.6f*u,cy+2.6f*u);
      g.DrawLine(gp,cx+2.6f*u,cy-2.6f*u,cx-2.6f*u,cy+2.6f*u);
     }else{
      g.DrawLine(gp,cx-2.8f*u,cy,cx+2.8f*u,cy);
     }
    }
    g.SmoothingMode=sm;
   }
  }
 }

 internal static class ServiceArtwork {
  internal static readonly Bitmap Antigravity=Load("Antigravity"),AntigravityIde=Load("AntigravityIDE"),Gemini=Load("Gemini");
  static Bitmap Load(string name){using(var stream=typeof(ServiceArtwork).Assembly.GetManifestResourceStream("Service."+name+".png"))using(var image=Image.FromStream(stream))return new Bitmap(image);}
 }
}
