using System.Drawing;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 internal sealed partial class Segmented {
  internal int PaintFailures;
  partial void RecordPaintFailureForTests(){PaintFailures++;}
  internal void InjectPaintFailureForTest(Graphics graphics){using var args=new PaintEventArgs(graphics,ClientRectangle);OnPaint(args);}
 }
 internal sealed partial class ServicePicker {
  internal int PaintFailures;
  partial void RecordPaintFailureForTests(){PaintFailures++;}
  internal void InjectPaintFailureForTest(Graphics graphics){using var args=new PaintEventArgs(graphics,ClientRectangle);OnPaint(args);}
 }
}
