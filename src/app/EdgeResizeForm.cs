using System;
using System.Drawing;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 /// <summary>
 /// A window without the Windows frame that can still be resized by its edges and corners.
 /// The web page fills the whole window and takes every mouse message, so a thin strip around it
 /// is kept free: only there does Windows ask the window itself what is under the mouse.
 /// </summary>
 internal class EdgeResizeForm : Form {
  const int WM_NCHITTEST = 0x84;
  const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
  const int Edge = 5, Corner = 16;   // at 96 dpi
  Size smallest;

  int Scaled(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

  protected EdgeResizeForm() { FormBorderStyle = FormBorderStyle.None; FitEdge(); }

  /// <summary>Smallest size at 96 dpi; never more than the screen has room for.</summary>
  protected void SetSmallest(Size size) { smallest = size; FitSmallest(DeviceDpi); }

  void FitSmallest(int dpi) {
   if (smallest.IsEmpty) return;
   Rectangle room = (IsHandleCreated ? Screen.FromHandle(Handle) : Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea;
   MinimumSize = new Size(Math.Min(smallest.Width * dpi / 96, room.Width), Math.Min(smallest.Height * dpi / 96, room.Height));
  }

  void FitEdge() {
   // A maximized window has nothing to drag: the page takes the whole screen.
   var want = new Padding(WindowState == FormWindowState.Maximized ? 0 : Scaled(Edge));
   if (Padding != want) Padding = want;
  }

  protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); FitEdge(); FitSmallest(DeviceDpi); }
  protected override void OnResize(EventArgs e) { FitEdge(); base.OnResize(e); }
  protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); FitEdge(); FitSmallest(e.DeviceDpiNew); }

  /// <summary>The edge or corner at a point of the window, 0 inside.</summary>
  int EdgeAt(Point p) {
   int edge = Scaled(Edge), corner = Scaled(Corner), w = ClientSize.Width, h = ClientSize.Height;
   bool left = p.X < edge, right = p.X >= w - edge, top = p.Y < edge, bottom = p.Y >= h - edge;
   if (!left && !right && !top && !bottom) return 0;
   bool nearLeft = p.X < corner, nearRight = p.X >= w - corner, nearTop = p.Y < corner, nearBottom = p.Y >= h - corner;
   if (nearTop && nearLeft) return HTTOPLEFT;
   if (nearTop && nearRight) return HTTOPRIGHT;
   if (nearBottom && nearLeft) return HTBOTTOMLEFT;
   if (nearBottom && nearRight) return HTBOTTOMRIGHT;
   return left ? HTLEFT : right ? HTRIGHT : top ? HTTOP : HTBOTTOM;
  }

  protected override void WndProc(ref Message m) {
   if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal) {
    int xy = unchecked((int)(long)m.LParam);   // two signed halves: a monitor to the left has negative coordinates
    int hit = EdgeAt(PointToClient(new Point((short)(xy & 0xFFFF), (short)(xy >> 16))));
    if (hit != 0) { m.Result = (IntPtr)hit; return; }
   }
   base.WndProc(ref m);
  }
 }
}
