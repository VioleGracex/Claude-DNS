using System;
using System.Drawing;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  internal bool DiagnosticEmbeddedForTest=>diagnosticPanel!=null&&diagnosticPanel.Visible&&diagnosticPanel.Parent==this&&diagnosticPanel.Bottom<=nav.Top;
  internal bool DiagnosticRecheckEnabledForTest=>diagnosticView?.RecheckEnabled==true;
  internal void ShowDiagnosticForTest(DoctorReport report)=>ShowDiagnostic(report);
 }
 internal sealed partial class DoctorView {
  internal bool RecheckEnabled=>recheck.Enabled;
 }
}
