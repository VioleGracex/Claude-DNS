using System;
using System.Drawing;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 // Preview of the support report: the user sees the text that will be saved (read-only, already redacted). OK = "save", Cancel = close without saving.
 internal sealed class ReportPreviewForm:CompactDialog {
  internal readonly TextBox Box=new TextBox();
  readonly PillButton save=new PillButton(),close=new PillButton();
  public string ReportText=>Box.Text;

  public ReportPreviewForm(string text):this(text,null){}
  public ReportPreviewForm(string text,Func<bool,string> regenerateWithMask) {
   SuspendLayout();
   AutoScaleDimensions=new SizeF(96f,96f);AutoScaleMode=AutoScaleMode.Dpi;
   Text=L.T("Предпросмотр отчёта");FormBorderStyle=FormBorderStyle.None;MaximizeBox=false;MinimizeBox=false;ShowInTaskbar=false;
   ClientSize=new Size(520,560);BackColor=Theme.Bg;ForeColor=Theme.Text;Font=Theme.F(10);StartPosition=FormStartPosition.CenterParent;
   var content=new Panel{Dock=DockStyle.Fill,Padding=new Padding(14,6,14,0),BackColor=Theme.Bg};
   var card=new RoundPanel{Dock=DockStyle.Fill,Padding=new Padding(12,10,8,10),Fill=Theme.Card,Border=Theme.Divider,Radius=Theme.RadiusCtrl};
   Box.Multiline=true;Box.ReadOnly=true;Box.WordWrap=true;Box.BorderStyle=BorderStyle.None;Box.BackColor=Theme.Card;Box.ForeColor=Theme.LogText;Box.Font=Theme.FontMono(8.5f);
   Box.Dock=DockStyle.Fill;Box.Text=(text??"").Replace("\r\n","\n").Replace("\n","\r\n");Box.TabStop=true;Box.AccessibleName=L.T("Отчёт для поддержки");
   var boxScroll=DarkVScrollBar.Attach(Box);boxScroll.Dock=DockStyle.Right;
   Box.HandleCreated+=(_,__)=>boxScroll.SyncFromTarget();
   card.Controls.Add(Box);card.Controls.Add(boxScroll);Box.BringToFront();content.Controls.Add(card);
   if(regenerateWithMask!=null){
    var maskOpt=new CheckBox{Text=L.T("Маскировать IP, локальные пути и имена адаптеров"),Checked=true,AutoSize=false,Dock=DockStyle.Top,Height=26,ForeColor=Theme.Muted,BackColor=Theme.Bg,Font=Theme.F(8.5f),Padding=new Padding(2,0,0,4)};
    maskOpt.CheckedChanged+=(_,__)=>{
     string next=regenerateWithMask(maskOpt.Checked)??"";
     Box.Text=next.Replace("\r\n","\n").Replace("\n","\r\n");
     Box.SelectionStart=0;Box.SelectionLength=0;
     boxScroll.SyncFromTarget();
    };
    content.Controls.Add(maskOpt);
   }
   Controls.Add(content);
   var hint=new Label{Text=L.T("Файл будет сохранён в таком виде. Имя пользователя, имя компьютера, личные папки и имена сетей вырезаны. Отчёт никуда не отправляется."),ForeColor=Theme.Muted,Font=Theme.F(8.5f),BackColor=Color.Transparent,Dock=DockStyle.Top,Height=62,Padding=new Padding(14,6,14,4),UseMnemonic=false};
   Controls.Add(hint);
   void FitHint(){
    float k=Theme.ScaleOf(this);
    int padH=(int)Math.Round(14*k),padT=(int)Math.Round(6*k),padB=(int)Math.Round(4*k);
    hint.Padding=new Padding(padH,padT,padH,padB);
    int availW=Math.Max(1,ClientSize.Width-padH*2);
    int textH=hint.GetPreferredSize(new Size(availW,0)).Height;
    hint.Height=Math.Max((int)Math.Round(44*k),textH+padT+padB+2);
   }
   SizeChanged+=(_,__)=>FitHint();
   DpiChangedAfterParent+=(_,__)=>FitHint();
   var actions=new TableLayoutPanel{Dock=DockStyle.Bottom,Height=58,Padding=new Padding(10,10,10,14),ColumnCount=2,RowCount=1,BackColor=Theme.Bg};
   actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));actions.RowStyles.Add(new RowStyle(SizeType.Percent,100));
   save.Text=L.T("Сохранить…");save.Font=Theme.F(9.5f,true);save.SetFill(Theme.Accent);save.ForeColor=Theme.ActionOn;save.Dock=DockStyle.Fill;save.Margin=new Padding(4,0,4,0);save.Click+=(_,__)=>{DialogResult=DialogResult.OK;Close();};
   close.Text=L.T("Закрыть");close.Font=Theme.F(9.5f,true);close.SetFill(Theme.Raised);close.ForeColor=Theme.Text;close.Dock=DockStyle.Fill;close.Margin=new Padding(4,0,4,0);close.Click+=(_,__)=>{DialogResult=DialogResult.Cancel;Close();};
   actions.Controls.Add(save,0,0);actions.Controls.Add(close,1,0);Controls.Add(actions);
   BuildDialogChrome();hint.BringToFront();content.BringToFront();ResumeLayout(true);
   FitHint();boxScroll.SyncFromTarget();Box.SelectionStart=0;Box.SelectionLength=0;
  }
 }
}
