using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 internal sealed partial class LogoBox {
  internal bool AmbientRunning=>false;
 }
 internal sealed partial class PillButton {
  internal void PaintForSnapshot(Graphics g)=>OnPaint(new PaintEventArgs(g,new Rectangle(0,0,Width,Height)));
  internal void PerformClickForTest(){if(Enabled&&Visible)OnClick(EventArgs.Empty);}
 }
 internal sealed partial class LinkRow {
  internal void ClickForTest()=>OnClick(EventArgs.Empty);
 }
 internal sealed partial class Segmented {
  internal void ClickForTest(int i){if(busy)return;if(i!=sel&&i>=0&&i<items.Length){SelectedIndex=i;SelectedIndexChanged?.Invoke(this,EventArgs.Empty);}}
 }
 internal sealed partial class ServicePicker {
  internal bool ClickForTest(int i)=>Toggle(i);
  internal bool SelectForTest(bool core,bool gemini,bool cli,bool ide,bool google){
   if(busy||!(core||gemini||cli||ide||google))return false;
   if(on[0]==core&&on[1]==ide&&on[2]==cli&&on[3]==gemini&&on[4]==google)return false;
   on[0]=core;on[1]=ide;on[2]=cli;on[3]=gemini;on[4]=google;for(int i=0;i<Count;i++)fill[i].To(on[i]?1f:0f,true);SelectionChanged?.Invoke(this,EventArgs.Empty);return true;
  }
  internal bool SelectForTest(bool core,bool gemini,bool google)=>SelectForTest(core,gemini,core,core,google);
 }
 internal sealed partial class ProfileTelemetry {
  internal string Summary=>summary;
  internal long[] Trend=>trend;
  internal TelemetryData Data=>data;
  internal void ClickForTest()=>OnClick(EventArgs.Empty);
 }
 internal sealed partial class PillSelect {
  internal void OpenForTest()=>OnClick(EventArgs.Empty);
  internal ContextMenuStrip OpenMenu=>menu;
  internal float HoverForTest=>hoverA.Value;
  internal void HoverForTestSet(bool on){if(on)OnMouseEnter(EventArgs.Empty);else OnMouseLeave(EventArgs.Empty);}
 }
 internal sealed partial class BenchTable {
  internal void ClickRowForTest(BenchRow row)=>RowClicked?.Invoke(row);
  internal RectangleF RowRectForTest(int i){float k=K,rh=RowH;return new RectangleF(5*k,HeaderH+i*rh+2*k,Width-10*k,rh-4*k);}
 }
 public static partial class UiSurfaceCheck {
  internal static Font CreateInjectedDpiFont(int dpi,float points,bool bold=false)=>Theme.PaintFont(points,dpi/96f,bold);
 }
}
