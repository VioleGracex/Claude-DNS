using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 internal enum ConflictFormAction {
  Cancel,
  Resolve,
  Rollback
 }

 internal sealed class ConflictResolveForm:CompactDialog {
  internal readonly TextBox SummaryBox=new();
  internal readonly PillButton ResolveBtn=new(),CancelBtn=new();
  internal readonly LinkLabel AdvancedToggle=new(),RollbackLink=new();
  readonly Panel advPanel=new();
  readonly CheckBox chkNrpt=new(),chkHosts=new(),chkDoh=new(),chkFirewall=new(),chkZapret=new(),chkProxy=new(),chkAltHosts=new(),chkPermanent=new();
  internal bool AltHostsOptionEnabled=>chkAltHosts.Enabled;
  internal string VisiblePlanText=>SummaryBox.Text;
  internal ConflictResolutionPlan PreviewPlan()=>CollectPlan();
  readonly ConflictScanReport scan;
  readonly bool willAutoConnect;
  bool advExpanded;

  public ConflictFormAction Action{get;private set;}=ConflictFormAction.Cancel;
  public ConflictResolutionPlan SelectedPlan{get;private set;}

  public ConflictResolveForm(ConflictScanReport report,bool willAutoConnect=false) {
   scan=report??throw new ArgumentNullException(nameof(report));
   this.willAutoConnect=willAutoConnect;
   SuspendLayout();
   AutoScaleDimensions=new SizeF(96,96);
   AutoScaleMode=AutoScaleMode.Dpi;
   Text=L.En?"Resolve network conflicts":"Устранение сетевых конфликтов";
   FormBorderStyle=FormBorderStyle.None;
   ShowInTaskbar=false;
   MaximizeBox=false;
   MinimizeBox=false;
   StartPosition=FormStartPosition.CenterParent;
   ClientSize=new Size(420,450);
   BackColor=Theme.Bg;
   ForeColor=Theme.Text;
   Font=Theme.F(9.5f);

   var headline=new Label{
    Text=L.En
     ?"Changes to other apps or Windows rules require your permission. A backup is saved before any edit."
     :"Изменение чужих правил и настроек Windows выполняется только с вашего согласия. Перед правками создаётся резервная копия.",
    Dock=DockStyle.Top,
    Height=46,
    Padding=new Padding(14,8,14,4),
    Font=Theme.F(8.8f),
    ForeColor=Theme.Muted,
    UseMnemonic=false
   };
   Controls.Add(headline);

   var content=new Panel{Dock=DockStyle.Fill,Padding=new Padding(14,4,14,0),BackColor=Theme.Bg};
   SummaryBox.Multiline=true;
   SummaryBox.ReadOnly=true;
   SummaryBox.WordWrap=true;
   SummaryBox.BorderStyle=BorderStyle.None;
   SummaryBox.BackColor=Theme.Card;
   SummaryBox.ForeColor=Theme.LogText;
   SummaryBox.Font=Theme.F(8.8f);
   SummaryBox.Dock=DockStyle.Fill;
   SummaryBox.Text=BuildReadableSummary();
   SummaryBox.AccessibleName=L.En?"Detected conflicts":"Обнаруженные конфликты";

   var scroll=DarkVScrollBar.Attach(SummaryBox);
   scroll.Dock=DockStyle.Right;
   SummaryBox.HandleCreated+=(_,__)=>scroll.SyncFromTarget();

   var summaryCard=new RoundPanel{Dock=DockStyle.Fill,Padding=new Padding(12,10,8,10),Fill=Theme.Card,Border=Theme.Divider,Radius=Theme.RadiusCtrl};
   summaryCard.Controls.Add(SummaryBox);
   summaryCard.Controls.Add(scroll);
   SummaryBox.BringToFront();

   var subLinks=new Panel{Dock=DockStyle.Bottom,Height=26,BackColor=Theme.Bg};
   AdvancedToggle.Text=L.En?"Advanced options ▸":"Расширенные параметры ▸";
   AdvancedToggle.AutoSize=true;
   AdvancedToggle.Location=new Point(2,4);
   AdvancedToggle.Font=Theme.F(8.5f);
   AdvancedToggle.LinkColor=Theme.AccentHover;
   AdvancedToggle.ActiveLinkColor=Theme.Accent;
   AdvancedToggle.VisitedLinkColor=Theme.AccentHover;
   AdvancedToggle.LinkBehavior=LinkBehavior.HoverUnderline;
   AdvancedToggle.LinkClicked+=(_,__)=>ToggleAdvanced();
   subLinks.Controls.Add(AdvancedToggle);

   if(scan.HasAnyBackup){
    RollbackLink.Text=L.En?"Roll back previous edits":"Откатить прошлые правки";
    RollbackLink.AutoSize=true;
    RollbackLink.Anchor=AnchorStyles.Top|AnchorStyles.Right;
    RollbackLink.Font=Theme.F(8.5f);
    RollbackLink.LinkColor=Theme.Amber;
    RollbackLink.ActiveLinkColor=Theme.Text;
    RollbackLink.VisitedLinkColor=Theme.Amber;
    RollbackLink.LinkBehavior=LinkBehavior.HoverUnderline;
    RollbackLink.Location=new Point(220,4);
    RollbackLink.LinkClicked+=(_,__)=>{Action=ConflictFormAction.Rollback;DialogResult=DialogResult.OK;Close();};
    subLinks.Controls.Add(RollbackLink);
    subLinks.Resize+=(_,__)=>{RollbackLink.Left=Math.Max(AdvancedToggle.Right+12,subLinks.ClientSize.Width-RollbackLink.Width-2);};
   }

   advPanel.Dock=DockStyle.Bottom;
   advPanel.BackColor=Theme.Bg;
   advPanel.Visible=false;
   advPanel.Padding=new Padding(0,4,0,4);
   BuildAdvancedChecks();

   content.Controls.Add(summaryCard);
   content.Controls.Add(advPanel);
   content.Controls.Add(subLinks);
   Controls.Add(content);

   var actions=new TableLayoutPanel{Dock=DockStyle.Bottom,Height=58,Padding=new Padding(10,10,10,14),ColumnCount=2,RowCount=1,BackColor=Theme.Bg};
   actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
   actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
   actions.RowStyles.Add(new RowStyle(SizeType.Percent,100));

   CancelBtn.Text=L.En?"Cancel":"Отмена";
   CancelBtn.Font=Theme.F(9.5f,true);
   CancelBtn.SetFill(Theme.Soft);
   CancelBtn.Dock=DockStyle.Fill;
   CancelBtn.Margin=new Padding(4,0,4,0);
   CancelBtn.TabIndex=0;
   CancelBtn.AccessibleRole=AccessibleRole.PushButton;
   CancelBtn.Click+=(_,__)=>Finish(false);

   ResolveBtn.Text=L.En?"Resolve & verify":"Устранить и проверить";
   ResolveBtn.Font=Theme.F(9.5f,true);
   ResolveBtn.SetFill(Theme.Accent);
   ResolveBtn.Dock=DockStyle.Fill;
   ResolveBtn.Margin=new Padding(4,0,4,0);
   ResolveBtn.TabIndex=1;
   ResolveBtn.AccessibleRole=AccessibleRole.PushButton;
   ResolveBtn.Click+=(_,__)=>Finish(true);

   actions.Controls.Add(CancelBtn,0,0);
   actions.Controls.Add(ResolveBtn,1,0);
   Controls.Add(actions);

   BuildDialogChrome();
   headline.BringToFront();
   content.BringToFront();
   ResumeLayout(true);
   scroll.SyncFromTarget();
   SummaryBox.SelectionStart=0;
   SummaryBox.SelectionLength=0;
   UpdateResolveButtonState();
  }

  void BuildAdvancedChecks() {
   var card=new RoundPanel{Dock=DockStyle.Fill,Fill=Theme.Card,Border=Theme.Line,Radius=Theme.RadiusCtrl,Padding=new Padding(10,6,10,6)};
   var flow=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,BackColor=Theme.Card};
   var def=ConflictResolver.DefaultPlan(scan);

   void AddOpt(CheckBox box,string text,bool isChecked,bool enabled) {
    box.Text=text;
    box.Checked=isChecked;
    box.Enabled=enabled;
    box.AutoSize=true;
    box.ForeColor=enabled?Theme.Text:Theme.Muted;
    box.Font=Theme.F(8.3f);
    box.Margin=new Padding(2,2,2,2);
    box.CheckedChanged+=(_,__)=>UpdateResolveButtonState();
    flow.Controls.Add(box);
   }

   AddOpt(chkNrpt,L.En?"Clean conflicting NRPT rules (keep unrelated)":"Убрать конфликтующие правила NRPT (сохраняя чужие)",def.ResolveNrpt,scan.CanResolveNrpt);
   AddOpt(chkHosts,L.En?"Clean conflicting entries in hosts file":"Убрать конфликтующие записи в файле hosts",def.ResolveHosts,scan.CanResolveHosts);
   AddOpt(chkDoh,L.En?"Replace conflicting Windows DoH entry":"Заменить чужую DoH-запись в Windows",def.ResolveDoh,scan.CanResolveDoh);
   AddOpt(chkFirewall,L.En?"Add scoped Windows Firewall Allow rules (443)":"Добавить точечные правила Windows Firewall (порт 443)",def.ResolveFirewall,scan.CanResolveFirewall);
   AddOpt(chkZapret,L.En?"Add scoped exclusions to Zapret (exclude-user)":"Добавить точечные исключения в Zapret (exclude-user)",def.ResolveZapret,scan.CanResolveZapret);
   AddOpt(chkProxy,L.En?"Disable unreachable local system/IDE proxy":"Отключить неработающий локальный прокси",def.CleanDeadProxy||def.CleanIdeProxy,scan.CanResolveProxy);
   bool hasExactTargets=scan.Input?.Targets==null||scan.Input.Targets.Any(t=>!string.IsNullOrWhiteSpace(t)&&!t.StartsWith(".",StringComparison.Ordinal));
   bool altAllowed=hasExactTargets&&!(scan.Input?.BridgeActive??false);
   AddOpt(chkAltHosts,L.En?"Use Scoped Alternative hosts mode (bypass GPO/VPN NRPT)":"Запасной режим hosts для выбранных доменов (обход GPO/VPN NRPT)",def.EnableAltHosts&&altAllowed,altAllowed);
   AddOpt(chkPermanent,L.En?"Do not restore foreign rules on Disconnect":"Не возвращать сторонние правила при отключении моста",def.PermanentCleanup,true);

   card.Controls.Add(flow);
   advPanel.Controls.Add(card);
   advPanel.Height=170;
  }

  void ToggleAdvanced() {
   advExpanded=!advExpanded;
   advPanel.Visible=advExpanded;
   AdvancedToggle.Text=advExpanded?(L.En?"Advanced options ▾":"Расширенные параметры ▾"):(L.En?"Advanced options ▸":"Расширенные параметры ▸");
   float k=Theme.ScaleOf(this);
   int delta=(int)Math.Round(150*k);
   Height=advExpanded?Math.Min(Screen.FromControl(this).WorkingArea.Height,Height+delta):Math.Max((int)Math.Round(420*k),Height-delta);
   FitToWorkArea();
  }

  string BuildReadableSummary() {
   var lines=new List<string>();
   if(scan.Input!=null&&scan.Input.PartialBridge){
    lines.Add(L.En
     ?$"Partial mode: active for {scan.Input.AppliedTargets.Length} domain(s), skipped {scan.Input.SkippedTargets.Length} foreign-controlled domain(s)."
     :$"Частичный режим: мост работает для {scan.Input.AppliedTargets.Length} домен., пропущено {scan.Input.SkippedTargets.Length} домен. под чужим контролем.");
    foreach(var fh in scan.Input.ForeignHealth??Array.Empty<ForeignTargetHealthRecord>()){
     string state=fh.Healthy?(L.En?"reachable":"доступен"):(L.En?"failing":"не отвечает");
     lines.Add($"  • {fh.Target}: {state}"+(string.IsNullOrEmpty(fh.Detail)?"":$" ({fh.Detail})"));
    }
   }
   foreach(var item in scan.Items){
    string tag=item.Severity switch{
     ConflictSeverity.AutoSafe=>L.En?"[Auto] ":"[Авто] ",
     ConflictSeverity.Blocking=>L.En?"[Blocking] ":"[Конфликт] ",
     ConflictSeverity.HardPolicy=>L.En?"[Policy/VPN] ":"[Политика/VPN] ",
     _=>L.En?"[Info] ":"[Инфо] "
    };
    lines.Add(tag+item.Title);
    if(!string.IsNullOrWhiteSpace(item.Detail))lines.Add("  "+item.Detail);
    if(!string.IsNullOrWhiteSpace(item.ActionHint))lines.Add("  → "+item.ActionHint);
   }
   if(lines.Count==0){
    lines.Add(L.En?"No active blocking conflicts detected. You can still use fallback hosts mode if DNS policy is ignored.":"Активных блокирующих конфликтов не найдено. При игнорировании NRPT можно включить запасной режим hosts.");
   }
   lines.Add("");
   lines.Add(L.En?"Planned actions (will run on confirmation):":"План действий (будет выполнено после нажатия):");
   var plan=CollectPlan();
   var planned=new List<string>();
   if(scan.Items.Any(i=>i.Severity==ConflictSeverity.AutoSafe))planned.Add(L.En?"Clean stale ClaudeDns:* rules":"Очистить устаревшие правила ClaudeDns:*");
   if(plan.ResolveNrpt)planned.Add(L.En?"Remove conflicting NRPT rules (backup saved)":"Убрать конфликтующие правила NRPT (с резервной копией)");
   if(plan.ResolveHosts)planned.Add(L.En?"Remove conflicting entries in hosts (backup saved)":"Убрать конфликтующие записи в hosts (с резервной копией)");
   if(plan.ResolveDoh)planned.Add(L.En?"Replace conflicting Windows DoH entry":"Заменить чужую DoH-запись в Windows");
   if(plan.ResolveFirewall)planned.Add(L.En?"Add scoped Windows Firewall Allow rules (443)":"Добавить точечные правила Windows Firewall (443)");
   if(plan.ResolveZapret)planned.Add(L.En?"Add scoped exclusions to Zapret (exclude-user)":"Добавить точечные исключения в Zapret (exclude-user)");
   if(plan.CleanDeadProxy||plan.CleanIdeProxy)planned.Add(L.En?"Disable unreachable local system/IDE proxy":"Отключить неработающий локальный прокси");
   if(plan.EnableAltHosts)planned.Add(L.En?"Enable scoped fallback hosts mode (no NRPT)":"Включить запасной режим hosts для выбранных доменов (без NRPT)");
   if(planned.Count==0)lines.Add(L.En?"  • None selected":"  • Ничего не выбрано");
   else foreach(var p in planned)lines.Add("  • "+p);
   if(plan.PermanentCleanup)lines.Add(L.En?"  • Foreign rules will NOT be restored on Disconnect":"  • Сторонние правила НЕ будут возвращены при отключении моста");
   if(willAutoConnect&&!plan.EnableAltHosts&&planned.Count>0){
    lines.Add(L.En?"After successful resolution, the bridge will connect automatically (UAC required).":"После успешного устранения мост подключится автоматически (потребуется UAC).");
   }
   return string.Join("\r\n",lines);
  }

  void UpdateResolveButtonState() {
   bool any=chkNrpt.Checked||chkHosts.Checked||chkDoh.Checked||chkFirewall.Checked||chkZapret.Checked||chkProxy.Checked||chkAltHosts.Checked||scan.Items.Any(i=>i.Severity==ConflictSeverity.AutoSafe);
   ResolveBtn.Enabled=any;
   SummaryBox.Text=BuildReadableSummary();
   SummaryBox.SelectionStart=0;
   SummaryBox.SelectionLength=0;
  }

  ConflictResolutionPlan CollectPlan()=>new ConflictResolutionPlan{
   ResolveStale=scan.CanResolveStale,
   ResolveNrpt=chkNrpt.Checked,
   ResolveHosts=chkHosts.Checked,
   ResolveDoh=chkDoh.Checked,
   ResolveFirewall=chkFirewall.Checked,
   ResolveZapret=chkZapret.Checked,
   CleanDeadProxy=chkProxy.Checked&&(scan.Input?.Proxy?.HasDeadLocalProxy??false),
   CleanIdeProxy=chkProxy.Checked&&(scan.Input?.Proxy?.IdeOverrides?.Length>0),
   EnableAltHosts=chkAltHosts.Checked,
   PermanentCleanup=chkPermanent.Checked
  };

  void Finish(bool accepted) {
   if(!accepted){Action=ConflictFormAction.Cancel;DialogResult=DialogResult.Cancel;Close();return;}
   SelectedPlan=CollectPlan();
   Action=ConflictFormAction.Resolve;
   DialogResult=DialogResult.OK;
   Close();
  }

  protected override void OnShown(EventArgs e){base.OnShown(e);CancelBtn.Focus();}
  protected override bool ProcessCmdKey(ref Message msg,Keys keyData) {
   if(keyData==Keys.Escape){Finish(false);return true;}
   if(keyData==Keys.Enter){
    if(ActiveControl==ResolveBtn&&ResolveBtn.Enabled){Finish(true);return true;}
    if(ActiveControl==CancelBtn){Finish(false);return true;}
    return true;
   }
   return base.ProcessCmdKey(ref msg,keyData);
  }
 }
}
