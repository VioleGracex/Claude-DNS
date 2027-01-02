using System;
using System.Drawing;
using System.Windows.Forms;
namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal Bitmap SmokePreview(string text,int dpi=0){
   using(var dlg=new ReportPreviewForm(text)){dlg.PrepareForCapture();dlg.Show();Application.DoEvents();if(dpi>0)UiSurfaceCheck.ChangeDpi(dlg,dpi);dlg.FitToWorkArea();Application.DoEvents();var bmp=new Bitmap(dlg.Width,dlg.Height);dlg.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));dlg.Close();return bmp;}
  }
 }
}
