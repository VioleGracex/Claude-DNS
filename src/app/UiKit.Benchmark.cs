using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace AntigravityGeminiDns {

 internal sealed class BenchRow {
  public string Id,Name,Slot;public ProfileResult Result;public bool Running,Stale,Selected,Inspected,ActiveOnBridge,Reserve;public string Note,CatalogNote;
 }

 // Benchmark results: rank, profile + verdict, availability, median/p95 DoH latency, TLS time. Colour-coded; the best row is outlined.
 internal sealed partial class BenchTable:Surface{
  public readonly List<BenchRow> Rows=new List<BenchRow>();
  public float Progress=-1;
  bool reserveExpanded;
  [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public bool ReserveExpanded{get=>reserveExpanded;set{if(reserveExpanded!=value){reserveExpanded=value;if(reserveExpanded&&HasReserve){int primCount=Rows.Count(r=>!r.Reserve);scrollPx=(int)Math.Round(Math.Max(0,(primCount-2)*RowH));}else{scrollPx=0;}ClampScroll();Invalidate();ReserveExpandedChanged?.Invoke(this,EventArgs.Empty);}}}
  public event EventHandler ReserveExpandedChanged;
  int tipRow=-2;   // the row under the cursor (-3 = reserve toggle row)
  int sortColumn=-1;bool descending;int focusedRow;
  int scrollPx;bool draggingThumb;int dragOffsetY;
  public BenchTable(){Font=Theme.F(8.5f);AccessibleRole=AccessibleRole.Table;AccessibleName=L.T("Замер DNS");}
  BenchRow[] SortSubset(IEnumerable<BenchRow> subset){
   var list=subset.ToArray();
   if(sortColumn<0)return list;
   if(sortColumn==0)return (descending?list.OrderByDescending(r=>r.Name,StringComparer.OrdinalIgnoreCase):list.OrderBy(r=>r.Name,StringComparer.OrdinalIgnoreCase)).ToArray();
   double Value(BenchRow row){var r=row.Result;if(r==null||!r.Final)return double.NaN;return sortColumn==1?r.Availability:sortColumn==2?Benchmark.DisplayMedian(r):r.TlsMs;}
   bool Missing(BenchRow row){double n=Value(row);return double.IsNaN(n)||n<0;}
   return list.OrderBy(r=>Missing(r)?1:0).ThenBy(r=>Missing(r)?0:Value(r)*(descending?-1:1)).ToArray();
  }
  BenchRow[] PrimaryRows=>SortSubset(Rows.Where(r=>!r.Reserve));
  BenchRow[] ReserveRows=>SortSubset(Rows.Where(r=>r.Reserve));
  internal bool HasReserve=>Rows.Any(r=>r.Reserve);
  internal BenchRow[] DisplayRows{
   get{
    var prim=PrimaryRows;
    if(!HasReserve||!reserveExpanded)return prim;
    return prim.Concat(ReserveRows).ToArray();
   }
  }
  internal void SortColumn(int column){if(column<0||column>=ColX.Length)return;descending=sortColumn==column?!descending:column==1;sortColumn=column;tipRow=-2;Invalidate();}
#if TESTS
  internal void SetScrollForTest(int px){scrollPx=px;ClampScroll();Invalidate();}
#endif
  internal int HeaderHeightPx=>(int)Math.Floor(HeaderH);
  internal BenchRow FocusedRow{get{var d=DisplayRows;return d.Length==0?null:d[Math.Clamp(focusedRow,0,d.Length-1)];}}
  protected override bool IsInputKey(Keys key)=>key==Keys.Up||key==Keys.Down||key==Keys.Home||key==Keys.End||key==Keys.Enter||key==Keys.Space||base.IsInputKey(key);
  protected override void OnKeyDown(KeyEventArgs e){
   var displayed=DisplayRows;
   if(displayed.Length>0&&(e.KeyCode==Keys.Up||e.KeyCode==Keys.Down||e.KeyCode==Keys.Home||e.KeyCode==Keys.End)){
    focusedRow=e.KeyCode==Keys.Home?0:e.KeyCode==Keys.End?displayed.Length-1:Math.Clamp(focusedRow+(e.KeyCode==Keys.Down?1:-1),0,displayed.Length-1);
    EnsureRowVisible(focusedRow);
    var cur=displayed[focusedRow];AccessibleDescription=Describe(cur);Invalidate();RowClicked?.Invoke(cur);e.Handled=true;
   }else if((e.Modifiers&(Keys.Control|Keys.Alt))==0&&e.KeyCode>=Keys.D1&&e.KeyCode<=Keys.D4){
    SortColumn((int)(e.KeyCode-Keys.D1));e.Handled=true;
   }else if((e.KeyCode==Keys.Enter||e.KeyCode==Keys.Space)&&displayed.Length>0){
    var cur=displayed[Math.Clamp(focusedRow,0,displayed.Length-1)];AccessibleDescription=Describe(cur);Invalidate();RowClicked?.Invoke(cur);e.Handled=true;
   }
   base.OnKeyDown(e);
  }
  static readonly float[] ColX={12,168,212,288};   // profile, availability, median, TLS (tabular right-aligned columns)
  static readonly float[] ColXScroll={12,164,208,276};   // slightly shifted left when scrollbar reserves 12dp on the right
  float[] ActiveCols=>NeedsScroll?ColXScroll:ColX;
  float HeaderH=>26*K;
  float ToggleRowH=>HasReserve?28*K:0f;
  float ProgressReserve=>Progress>=0?6*K:0f;
  float SectionHeaderH=>HasReserve&&reserveExpanded?22*K:0f;
  float ViewportBottom=>Math.Max(HeaderH+1f,Height-ToggleRowH-ProgressReserve-2*K);
  float ViewportH=>Math.Max(1f,ViewportBottom-HeaderH);
  float RowH{
   get{
    int count=DisplayRows.Length;
    if(count==0)return 36*K;
    float fit=Math.Min(60*K,ViewportH/count);
    return Math.Max(31*K,fit);
   }
  }
  float TotalContentH{
   get{
    int primCount=Rows.Count(r=>!r.Reserve);
    int resCount=reserveExpanded?Rows.Count(r=>r.Reserve):0;
    return (primCount+resCount)*RowH+SectionHeaderH;
   }
  }
  int MaxScroll=>Math.Max(0,(int)Math.Ceiling(TotalContentH-ViewportH));
  bool NeedsScroll=>MaxScroll>1;
  void ClampScroll(){scrollPx=Math.Clamp(scrollPx,0,MaxScroll);}
  float RowTopInContent(int displayIdx){
   int primCount=Rows.Count(r=>!r.Reserve);
   float y=displayIdx*RowH;
   if(HasReserve&&reserveExpanded&&displayIdx>=primCount)y+=SectionHeaderH;
   return y;
  }
  float SectionTopInContent=>Rows.Count(r=>!r.Reserve)*RowH;
  void EnsureRowVisible(int displayIdx){
   if(!NeedsScroll)return;
   float top=RowTopInContent(displayIdx),bot=top+RowH;
   if(top<scrollPx)scrollPx=(int)Math.Floor(top);
   else if(bot>scrollPx+ViewportH)scrollPx=(int)Math.Ceiling(bot-ViewportH);
   ClampScroll();
  }
  RectangleF ScrollThumbRect(){
   float k=K,pad=4*k,tw=4*k,x=Width-tw-4*k,trackTop=(float)Math.Ceiling(HeaderH)+pad,trackH=Math.Max(1f,(float)Math.Floor(ViewportBottom)-trackTop-pad);
   float ratio=Math.Clamp(ViewportH/Math.Max(1f,TotalContentH),0f,1f);
   float thumbH=Math.Max(20*k,Math.Min(trackH,trackH*ratio));
   float t=MaxScroll<=0?0f:Math.Clamp((float)scrollPx/MaxScroll,0f,1f);
   return new RectangleF(x,trackTop+(trackH-thumbH)*t,tw,thumbH);
  }
  int HitTestSlot(int y){
   if(y<HeaderH)return -1;
   if(HasReserve&&y>=ViewportBottom)return -3;
   float cy=y-HeaderH+scrollPx;
   int primCount=Rows.Count(r=>!r.Reserve);
   float rh=RowH,primEnd=primCount*rh;
   if(cy<primEnd){int i=(int)(cy/rh);return i>=0&&i<primCount?i:-1;}
   if(HasReserve&&reserveExpanded){
    float secEnd=primEnd+SectionHeaderH;
    if(cy<secEnd)return -1;
    int resCount=Rows.Count(r=>r.Reserve);
    int ri=(int)((cy-secEnd)/rh);
    return ri>=0&&ri<resCount?primCount+ri:-1;
   }
   return -1;
  }
  public static string VerdictText(string v)=>L.T(v=="Good"?"Работает":v=="Slow"?"Медленно":v=="Flaky"?"Нестабильно":v=="Partial"?"Частично":v=="Incompatible"?"Нет подтверждения":v=="Dead"?"Недоступен":v=="NotMeasured"?"Не измерен":"Измеряю…");
  public static Color VerdictColor(string v)=>v=="Good"?Theme.Green:v=="Slow"||v=="Flaky"||v=="Partial"?Theme.Amber:v=="Dead"||v=="Incompatible"?Theme.Red:v=="NotMeasured"?Theme.Muted:Theme.Accent;
  static Color AvailColor(double a)=>Latency.OfAvailability(a);
  static Color AvailCellColor(ProfileResult r){
   Color baseTone=AvailColor(r.Availability);
   if(baseTone==Theme.Green&&r.Final&&(!r.DomainsOk||r.Verdict=="Partial"||r.Verdict=="Flaky"||r.Verdict=="Incompatible"))return Theme.Amber;
   return baseTone;
  }
  static Color LatColor(long ms)=>Latency.Of(ms);
  // Distinct visual row states:
  // - Selected (current/active profile): Theme.NavSel fill + green outline + active/current tag
  // - Inspected (clicked row pending apply): crisp accent-tinted fill + Theme.Accent outline
  // - Hover: clearly visible neutral lift (+8.5% white) + Theme.Line border
  // - Running: subtle accent breath
  internal static Color RowTint(bool selected,bool hover,bool running)=>selected?(hover?Theme.Mix(Theme.NavSel,Color.White,.07f):Theme.NavSel):running?Theme.Mix(Theme.Card,Theme.Accent,.06f):hover?Theme.Mix(Theme.Card,Color.White,.085f):Theme.Card;
  internal static Color RowTint(bool selected,bool inspected,bool hover,bool running)=>selected?RowTint(true,hover,running):inspected?(hover?Theme.Mix(Theme.Card,Theme.Accent,.22f):Theme.Mix(Theme.Card,Theme.Accent,.15f)):RowTint(false,hover,running);
  static string Ms(long ms)=>ms<0?"—":ms.ToString();
  static string DescribeDomainFailure(DomainResult d){
   if(d.Resolved&&d.TlsOk)return L.T("резолв + TLS ок (")+d.Reachable+"/"+d.Answers+")";
   if(d.Resolved)return L.T("резолв ок, ошибка TLS")+(string.IsNullOrEmpty(d.Error)?"":" ("+d.Error+")");
   if(d.Error==AnswerSanity.Code)return L.T("непубличный ответ DNS (BOGUS_ANSWER)");
   if(d.Error=="DOH_TLS_FAILURE"||d.Error=="DOH_TLS_FAILURE_OR_UNREACHABLE")return L.T("ошибка TLS DoH-провайдера");
   return L.T("нет ответа")+(string.IsNullOrEmpty(d.Error)?"":" ("+d.Error+")");
  }
  public string Describe(BenchRow r) {
   var x=r.Result;if(x==null)return r.Name+(r.Note==null?"":"\n"+r.Note);
   var s=new System.Text.StringBuilder();
   s.Append(r.Name+"  ·  "+VerdictText(x.Verdict));
   s.Append("\n"+L.T("Ответы DoH: ")+(int)Math.Round(x.Availability*100)+"% ("+x.Successes+L.T(" из ")+x.Attempts+L.T(" раундов)"));
   s.Append("\n"+Benchmark.LatencyDescription(x,L.En)+"  ·  TLS "+Ms(x.TlsMs)+L.T(" мс"));
   s.Append("\n"+L.T("Стабильность ответов: ")+(int)Math.Round(x.Stability*100)+"%  ·  "+L.T("достижимость адресов: ")+(int)Math.Round(x.Reach*100)+"%");
   foreach(var d in x.Domains)s.Append("\n"+d.Host.Split('.')[0]+": "+DescribeDomainFailure(d));
   if(!string.IsNullOrEmpty(x.Detail))s.Append("\n"+x.Detail);
   if(r.Note!=null)s.Append("\n"+r.Note);
   return s.ToString();   // long provider notes live in the details panel (click a row), not in this tooltip

  }
  public event Action<BenchRow> RowClicked;
  
  
  protected override void OnMouseWheel(MouseEventArgs e){
   base.OnMouseWheel(e);
   if(!NeedsScroll)return;
   int step=(int)Math.Round(RowH*1.5f);
   scrollPx=Math.Clamp(scrollPx-(e.Delta>0?step:-step),0,MaxScroll);
   Invalidate();
  }
  protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);ClampScroll();}
  protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);if(tipRow!=-2){tipRow=-2;Invalidate();}}
  protected override void OnMouseDown(MouseEventArgs e){
   base.OnMouseDown(e);
   if(e.Button==MouseButtons.Left&&NeedsScroll&&e.X>=Width-(int)(12*K)&&e.Y>=HeaderH&&e.Y<ViewportBottom){
    var thumb=ScrollThumbRect();
    if(e.Y>=thumb.Top&&e.Y<=thumb.Bottom){draggingThumb=true;dragOffsetY=(int)(e.Y-thumb.Top);Capture=true;}
    else{
     int page=(int)Math.Max(RowH,ViewportH-RowH);
     scrollPx=Math.Clamp(scrollPx+(e.Y<thumb.Top?-page:page),0,MaxScroll);
     Invalidate();
    }
   }
  }
  protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);if(draggingThumb){draggingThumb=false;Capture=false;Invalidate();}}
  protected override void OnMouseClick(MouseEventArgs e){
   base.OnMouseClick(e);
   if(NeedsScroll&&e.X>=Width-(int)(12*K)&&e.Y>=HeaderH&&e.Y<ViewportBottom)return;
   if(e.Y<HeaderH){var cols=ActiveCols;int column=0;while(column<cols.Length-1&&e.X>=cols[column+1]*K)column++;SortColumn(column);return;}
   int i=HitTestSlot(e.Y);
   if(i==-3){ReserveExpanded=!ReserveExpanded;return;}
   var displayed=DisplayRows;
   if(i>=0&&i<displayed.Length){focusedRow=i;AccessibleDescription=Describe(displayed[i]);Invalidate();RowClicked?.Invoke(displayed[i]);}
  }
  protected override void OnMouseMove(MouseEventArgs e){
   base.OnMouseMove(e);
   if(draggingThumb&&NeedsScroll){
    float k=K,pad=3*k,trackTop=HeaderH+pad,trackH=Math.Max(1f,ViewportH-2*pad);
    var thumb=ScrollThumbRect();
    float travel=Math.Max(1f,trackH-thumb.Height);
    float t=Math.Clamp((e.Y-dragOffsetY-trackTop)/travel,0f,1f);
    scrollPx=Math.Clamp((int)Math.Round(t*MaxScroll),0,MaxScroll);
    Invalidate();
    return;
   }
   int i=NeedsScroll&&e.X>=Width-(int)(12*K)&&e.Y>=HeaderH&&e.Y<ViewportBottom?-1:HitTestSlot(e.Y);
   if(i!=tipRow){tipRow=i;Invalidate();}Cursor=e.Y<HeaderH||i>=0||i==-3?Cursors.Hand:Cursors.Default;
  }
  // One table on one card: rows divided by hairlines (no box per row, no box per value). The profile in use carries the accent bar and a tint,
  // the winner of a fresh measurement a green rank and the «лучший» badge. A measurement from an earlier run keeps its verdicts and muted figures.
  protected override void OnPaint(PaintEventArgs e){
   var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;
   ClampScroll();
   bool showScroll=NeedsScroll;
   float scrollReserve=showScroll?12*k:0f;
   using(var p=Theme.Round(new RectangleF(0,0,Width-1,Height-1),Theme.RadiusCtrl*k))using(var b=new SolidBrush(Theme.Card))using(var pen=new Pen(Theme.Divider)){g.FillPath(b,p);g.DrawPath(pen,p);}
   var flags=TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis;
   var clipFlags=flags|TextFormatFlags.PreserveGraphicsClipping;
   var cols=showScroll?ColXScroll:ColX;
   float tableRight=(Width-scrollReserve)/k-8;   // the last column ends here (layout units)
   float ColEnd(int c)=>c<cols.Length-1?cols[c+1]:tableRight;
   using(var hf=Theme.PaintFont(8.25f,k,true)) {
    string[] heads={L.T("ПРОФИЛЬ"),"DoH",(L.En?"MEDIAN":"МЕДИАНА"),"TLS"};
    for(int c=0;c<heads.Length;c++){
     float x=cols[c]*k,w=(ColEnd(c)-cols[c])*k;
     var cell=new Rectangle((int)x,0,(int)(c>=1?w-8*k:w),(int)HeaderH);
     Color ink=c==sortColumn?Theme.Text:Theme.TextSub;
     TextRenderer.DrawText(g,heads[c]+(c==sortColumn?(descending?" ↓":" ↑"):""),hf,cell,ink,flags|(c>=1?TextFormatFlags.Right:TextFormatFlags.Left));
    }
   }
   int clipTop=(int)Math.Ceiling(HeaderH);
   int clipBot=(int)Math.Floor(ViewportBottom);
   using(var pen=new Pen(Theme.Divider,k))g.DrawLine(pen,12*k,clipTop-1,Width-12*k,clipTop-1);
   float rh=RowH;
   var displayed=DisplayRows;
   int primCount=Rows.Count(r=>!r.Reserve);
   var clipState=g.Save();
   g.SetClip(new Rectangle(1,clipTop,Math.Max(1,Width-2),Math.Max(1,clipBot-clipTop)));
   using(var vf=Theme.PaintFont(9.5f,k,true))using(var uf=Theme.PaintFont(8.25f,k))
   for(int i=0;i<displayed.Length;i++) {
    float rowTop=clipTop+RowTopInContent(i)-scrollPx;
    if(rowTop+rh<=clipTop||rowTop>=clipBot)continue;
    var row=displayed[i];var r=row.Result;bool best=r!=null&&r.Final&&!row.Stale&&(r.Best||(r.Rank==1&&r.DomainsOk&&Benchmark.CanSelect(r)));
    bool isHover=i==tipRow;
    bool isInspected=row.Inspected&&!row.Selected;
    var rect=new RectangleF(5*k,rowTop+1*k,Width-10*k-scrollReserve,rh-2*k);
    if(row.Selected||isInspected||isHover||row.Running){
     using(var path=Theme.Round(rect,Theme.RadiusSm*k))using(var b=new SolidBrush(RowTint(row.Selected,isInspected,isHover,row.Running))){
      g.FillPath(b,path);
      if(row.Selected){
       Color activeBorder=row.ActiveOnBridge?Theme.GreenSolid:Theme.Mix(Theme.Green,Theme.Accent,.35f);
       using(var pen=new Pen(activeBorder,row.ActiveOnBridge?1.5f:1.25f))g.DrawPath(pen,path);
      }else if(isInspected){
       using(var pen=new Pen(Theme.Accent,1.5f))g.DrawPath(pen,path);
      }else if(isHover){
       using(var pen=new Pen(Theme.Line,1f))g.DrawPath(pen,path);
      }
     }
    }
    if(Focused&&ShowFocusCues&&i==focusedRow)using(var path=Theme.Round(rect,Theme.RadiusSm*k))using(var pen=new Pen(Theme.Focus,1.5f*k))g.DrawPath(pen,path);
    bool isLastInSection=HasReserve&&i==primCount-1;
    bool nextFramed=i+1<displayed.Length&&(displayed[i+1].Selected||displayed[i+1].Inspected);
    if(i<displayed.Length-1&&!isLastInSection&&!row.Selected&&!isInspected&&!nextFramed)using(var pen=new Pen(Theme.Divider,k))g.DrawLine(pen,ColX[0]*k,rowTop+rh,Width-12*k-scrollReserve,rowTop+rh);
    int ry=(int)rect.Y,rhh=(int)rect.Height;
    // Line 1: full profile name without truncation; Line 2: verdict status + compact badge ("на мосте" / "выбран" / "лучший")
    int nameX=(int)(cols[0]*k),nameW=(int)((cols[1]-cols[0]+2)*k);
    int lineH=(int)(rhh*.46f),top=ry+(int)(rhh*.05f);
    string rowTag=row.Selected?(row.ActiveOnBridge?L.T("на мосте"):L.T("выбран")):(best?L.T("лучший"):null);
    Color rowTagColor=row.Selected?(row.ActiveOnBridge?Theme.Green:Theme.TextSub):Theme.Green;
    using(var nf=Theme.Fit(g,row.Name,9f,7.75f,Math.Max(1,nameW),true,scale:k)){
     TextRenderer.DrawText(g,row.Name,nf,new Rectangle(nameX,top,Math.Max(1,nameW),lineH),Theme.Text,clipFlags);
    }
    string v=r==null?(row.Running?"Pending":"None"):r.Verdict;
    bool domainsIncomplete=r!=null&&r.Final&&r.Domains!=null&&r.Domains.Length>0&&r.Domains.Any(d=>d.Error=="NOT_CHECKED");
    bool partialIncomplete=v=="Partial"&&r!=null&&r.Final&&(r.Truncated||!Benchmark.CompleteCoverage(r));
    string domainPart=(domainsIncomplete||partialIncomplete)?" · "+L.T("неполный замер")
     :(r!=null&&r.Final&&r.Attempts>0&&r.Domains.Length>0?" · "+r.Domains.Count(d=>d.Resolved&&d.TlsOk)+"/"+r.Domains.Length:"");
    string status=r==null?(row.Running?L.T("Измеряю…"):(row.Note??L.T("Не измерен"))):(v=="Pending"?L.T("Измеряю…")+" "+r.Attempts+"/…":VerdictText(v)+domainPart);
    Color statusInk=r==null?(row.Running?Theme.AccentHover:Theme.Muted):v=="Pending"?Theme.AccentHover:row.Stale?Theme.Mix(VerdictColor(v),Theme.Muted,.45f):VerdictColor(v);
    float dot=5.5f*k;bool showDot=r!=null&&r.Final;
    int off=showDot?(int)(dot+4.5f*k):0;
    int sy=ry+(int)(rhh*.51f),sh=(int)(rhh*.43f);
    int badgeW=0,badgeGap=(int)(5*k);
    if(rowTag!=null)using(var tf=Theme.PaintFont(6.75f,k,true))badgeW=TextRenderer.MeasureText(g,rowTag,tf,Size.Empty,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine).Width+(int)(10*k);
    int statusRoom=Math.Max(1,nameW-off-(badgeW>0?badgeW+badgeGap:0));
    using(var sf=Theme.Fit(g,status,8.25f,7.25f,statusRoom,scale:k)){
     if(showDot)using(var b=new SolidBrush(statusInk))g.FillEllipse(b,nameX,sy+(sh-dot)/2f,dot,dot);
     int sw=Math.Min(statusRoom,TextRenderer.MeasureText(g,status,sf,Size.Empty,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine).Width);
     TextRenderer.DrawText(g,status,sf,new Rectangle(nameX+off,sy,statusRoom,sh),showDot?Theme.Mix(statusInk,Theme.Muted,.35f):statusInk,clipFlags);
     if(rowTag!=null){
      int bx=Math.Min(nameX+nameW-badgeW,nameX+off+sw+badgeGap);
      float bh=Math.Min(sh-1*k,13.5f*k);
      var br=new RectangleF(bx,sy+(sh-bh)/2f,badgeW,bh);
      using(var bp=Theme.Round(br,bh/2f))using(var bb=new SolidBrush(Theme.Mix(Theme.Card,rowTagColor,.18f)))using(var pen=new Pen(Theme.Mix(Theme.Card,rowTagColor,.42f),1f)){
       g.FillPath(bb,bp);g.DrawPath(pen,bp);
      }
      using(var tf=Theme.PaintFont(6.75f,k,true))
       TextRenderer.DrawText(g,rowTag,tf,Rectangle.Round(br),Theme.Mix(rowTagColor,Color.White,.18f),clipFlags|TextFormatFlags.HorizontalCenter);
     }
    }
    // the figures
    for(int c=1;c<cols.Length;c++){
     var cell=new RectangleF(cols[c]*k,ry,(ColEnd(c)-cols[c])*k,rhh);
     string text="—";Color ink=Theme.Mix(Theme.Muted,Theme.Card,.3f);
     if(r!=null&&r.Attempts>0){
      text=c==1?(int)Math.Round(r.Availability*100)+"%":c==2?(Benchmark.DisplayMedian(r)<0?"—":Benchmark.DisplayMedian(r)+(L.En?" ms":" мс")):(r.TlsMs<0?"—":r.TlsMs+(L.En?" ms":" мс"));
      if(text!="—"){ink=c==1?AvailCellColor(r):c==2?LatColor(Benchmark.DisplayMedian(r)):Latency.OfTls(r.TlsMs);}
      if(row.Stale&&text!="—"){ink=Theme.Mix(ink,Theme.Muted,.35f);}
     }
     ValueUnitLayout.DrawRight(g,text,vf,uf,cell,ink,Theme.Muted,Theme.Card,0f,k,preserveClip:true);
    }
   }
   if(HasReserve&&reserveExpanded){
    float secY=clipTop+SectionTopInContent-scrollPx,secH=SectionHeaderH;
    if(secY+secH>clipTop&&secY<clipBot){
     using(var pen=new Pen(Theme.Divider,k))g.DrawLine(pen,12*k,secY+1*k,Width-12*k-scrollReserve,secY+1*k);
     using(var sf=Theme.PaintFont(7.5f,k,true))
      TextRenderer.DrawText(g,L.T("РЕЗЕРВНЫЙ ПУЛ"),sf,new Rectangle((int)(ColX[0]*k),(int)(secY+2*k),(int)(Width-24*k-scrollReserve),(int)(secH-2*k)),Theme.Muted,clipFlags);
    }
   }
   g.Restore(clipState);
   if(showScroll){
    var thumb=ScrollThumbRect();
    using(var p=Theme.Round(thumb,thumb.Width/2f))using(var b=new SolidBrush(draggingThumb?Theme.Accent:Theme.BorderStrong))g.FillPath(b,p);
   }
   if(HasReserve){
    float togY=clipBot,togH=ToggleRowH;
    using(var pen=new Pen(Theme.Divider,k))g.DrawLine(pen,12*k,togY,Width-12*k,togY);
    var tr=new RectangleF(5*k,togY+2*k,Width-10*k,togH-2*k);
    if(tipRow==-3)using(var path=Theme.Round(tr,Theme.RadiusSm*k))using(var b=new SolidBrush(Theme.RowHover))g.FillPath(b,path);
    int resCount=Rows.Count(r=>r.Reserve);
    string label=reserveExpanded?("▾  "+L.T("Скрыть резервный пул")+" ("+resCount+")"):("▸  "+L.T("Резервный пул")+" ("+resCount+")");
    using(var tf=Theme.PaintFont(8.25f,k,true)){
     TextRenderer.DrawText(g,label,tf,Rectangle.Round(tr),tipRow==-3?Theme.StatusInfo:Theme.Muted,flags|TextFormatFlags.HorizontalCenter);
    }
   }
   if(Progress>=0){
    var track=new RectangleF(12*k,Height-4.5f*k,Width-24*k,2.5f*k);
    using(var b=new SolidBrush(Theme.Mix(Theme.Card,Theme.Line,.6f)))g.FillRectangle(b,track);
    using(var b=new SolidBrush(Theme.Accent))g.FillRectangle(b,track.X,track.Y,track.Width*Math.Min(1f,Progress),track.Height);
   }
  }
 }
}
