using System;
using System.Drawing;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 internal sealed partial class ProviderConsentForm:CompactDialog {
  internal readonly TextBox Details=new();
  internal readonly PillButton Allow=new(),CancelChoice=new();
  public ProviderConsentForm(string title,string detail) {
   SuspendLayout();AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
   Text=title;FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;MaximizeBox=false;MinimizeBox=false;
   StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(400,460);BackColor=Theme.Bg;ForeColor=Theme.Text;Font=Theme.F(10);
   var content=new Panel{Dock=DockStyle.Fill,Padding=new Padding(14,6,14,0),BackColor=Theme.Bg};
   Details.Multiline=true;Details.ReadOnly=true;Details.WordWrap=true;Details.BorderStyle=BorderStyle.None;
   Details.BackColor=Theme.Card;Details.ForeColor=Theme.LogText;Details.Font=Theme.F(9f);Details.Dock=DockStyle.Fill;
   Details.Text=(detail??"").Replace("\r\n","\n").Replace("\n","\r\n");Details.AccessibleName=L.En?"Providers and service scope":"Провайдеры и выбранные сервисы";Details.TabIndex=2;
   var detailsScroll=DarkVScrollBar.Attach(Details);detailsScroll.Dock=DockStyle.Right;
   Details.HandleCreated+=(_,__)=>detailsScroll.SyncFromTarget();
   var card=new RoundPanel{Dock=DockStyle.Fill,Padding=new Padding(12,10,8,10),Fill=Theme.Card,Border=Theme.Divider,Radius=Theme.RadiusCtrl};
   card.Controls.Add(Details);card.Controls.Add(detailsScroll);Details.BringToFront();
   var scopeCard=new RoundPanel{Dock=DockStyle.Top,Height=42,Padding=new Padding(10,5,10,5),Margin=new Padding(0,0,0,6),Fill=Theme.Card,Border=Theme.Divider,Radius=Theme.RadiusCtrl};
   var scopeLbl=new Label{Dock=DockStyle.Fill,Text=L.En?"1. Scope: only selected Google/Antigravity domains use this DoH resolver.":"1. Область: через выбранный DoH-резолвер идут только выбранные домены.",ForeColor=Theme.TextSub,Font=Theme.FontMeta(),UseMnemonic=false};
   scopeCard.Controls.Add(scopeLbl);
   var trustCard=new RoundPanel{Dock=DockStyle.Top,Height=42,Padding=new Padding(10,5,10,5),Margin=new Padding(0,0,0,6),Fill=Theme.StatusInfoBg,Border=Theme.Divider,Radius=Theme.RadiusCtrl};
   var trustLbl=new Label{Dock=DockStyle.Fill,Text=L.En?"2. Verification: TLS and addresses are checked locally; nothing is sent to third parties.":"2. Проверка: TLS и адреса проверяются локально; данные никуда не передаются.",ForeColor=Theme.Text,Font=Theme.FontMeta(),UseMnemonic=false};
   trustCard.Controls.Add(trustLbl);
   content.Controls.Add(card);content.Controls.Add(trustCard);content.Controls.Add(scopeCard);Controls.Add(content);
   var headline=new Label{Text=L.En?"Confirm DNS provider":"Подтверждение DNS-провайдера",Dock=DockStyle.Top,Height=40,Padding=new Padding(14,8,14,4),Font=Theme.F(11.5f,true),ForeColor=Theme.Text,UseMnemonic=false};Controls.Add(headline);
   void FitHeadline(){
    float k=Theme.ScaleOf(this);
    int padH=(int)Math.Round(14*k),padT=(int)Math.Round(8*k),padB=(int)Math.Round(4*k);
    headline.Padding=new Padding(padH,padT,padH,padB);
    int availW=Math.Max(1,ClientSize.Width-padH*2);
    int textH=headline.GetPreferredSize(new Size(availW,0)).Height;
    headline.Height=Math.Max((int)Math.Round(40*k),textH+padT+padB);
    bool showCards=ClientSize.Height>=(int)Math.Round(340*k);
    scopeCard.Visible=trustCard.Visible=showCards;
    int cardTextW=Math.Max(1,ClientSize.Width-(int)Math.Round(48*k));
    scopeCard.Height=Math.Max((int)Math.Round(38*k),scopeLbl.GetPreferredSize(new Size(cardTextW,0)).Height+(int)Math.Round(12*k));
    trustCard.Height=Math.Max((int)Math.Round(38*k),trustLbl.GetPreferredSize(new Size(cardTextW,0)).Height+(int)Math.Round(12*k));
   }
   SizeChanged+=(_,__)=>FitHeadline();
   DpiChangedAfterParent+=(_,__)=>FitHeadline();
   var actions=new TableLayoutPanel{Dock=DockStyle.Bottom,Height=58,Padding=new Padding(10,10,10,14),ColumnCount=2,RowCount=1,BackColor=Theme.Bg};
   actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));actions.RowStyles.Add(new RowStyle(SizeType.Percent,100));
   CancelChoice.Text=L.En?"Cancel":"Отмена";CancelChoice.Font=Theme.F(9.5f,true);CancelChoice.SetFill(Theme.Raised);CancelChoice.ForeColor=Theme.Text;CancelChoice.Dock=DockStyle.Fill;CancelChoice.Margin=new Padding(4,0,4,0);CancelChoice.TabIndex=0;CancelChoice.AccessibleRole=AccessibleRole.PushButton;
   Allow.Text=L.En?"Allow & connect":"Разрешить и подключить";Allow.Font=Theme.F(9.5f,true);Allow.SetFill(Theme.Accent);Allow.ForeColor=Theme.ActionOn;Allow.Dock=DockStyle.Fill;Allow.Margin=new Padding(4,0,4,0);Allow.TabIndex=1;Allow.AccessibleRole=AccessibleRole.PushButton;
   CancelChoice.Click+=(_,__)=>Finish(false);Allow.Click+=(_,__)=>Finish(true);
   actions.Controls.Add(CancelChoice,0,0);actions.Controls.Add(Allow,1,0);Controls.Add(actions);
   BuildDialogChrome();headline.BringToFront();content.BringToFront();ResumeLayout(true);
   FitHeadline();detailsScroll.SyncFromTarget();Details.SelectionStart=0;Details.SelectionLength=0;
  }
  void Finish(bool accepted){DialogResult=accepted?DialogResult.Yes:DialogResult.Cancel;Close();}
  protected override void OnShown(EventArgs e){base.OnShown(e);CancelChoice.Focus();}
  protected override bool ProcessCmdKey(ref Message msg,Keys keyData) {
   if(keyData==Keys.Escape){Finish(false);return true;}
   if(keyData==Keys.Enter){
    if(ActiveControl==Allow){Finish(true);return true;}
    if(ActiveControl==CancelChoice){Finish(false);return true;}
    return true;
   }
   return base.ProcessCmdKey(ref msg,keyData);
  }
  
  internal static bool Confirm(IWin32Window owner,string title,string detail) {
   using var dialog=new ProviderConsentForm(title,detail);return dialog.ShowDialog(owner)==DialogResult.Yes;
  }
 }
}
