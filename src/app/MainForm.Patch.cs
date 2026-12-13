using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  enum PatchBusyKind { None, Scanning, DryRun, Applying, Restoring }

  static readonly PatchTargetId[] PatchTargets={PatchTargetId.Antigravity,PatchTargetId.AntigravityIde,PatchTargetId.CliAgy,PatchTargetId.ClaudeCli,PatchTargetId.ClaudeDesktop,PatchTargetId.Cline};

  RoundPanel patchStatusCard,patchActionCard,patchOutputCard;
  readonly Panel patchStatusDot=new Panel();
  readonly Dictionary<PatchTargetId,bool> patchInUse=new Dictionary<PatchTargetId,bool>();
  readonly Segmented patchTargetSel=new Segmented();
  readonly Label patchBadge=new Label(),patchPath=new Label(),patchVer=new Label(),patchCompat=new Label(),patchRuleCap=new Label(),patchOutputCap=new Label(),patchNote=new Label();
  readonly LinkLabel patchPathToggle=new LinkLabel();
  readonly PillSelect patchRuleSelect=new PillSelect(),patchCopySelect=new PillSelect();
  readonly PillButton patchScanBtn=new PillButton(),patchBrowseBtn=new PillButton(),patchResetPathBtn=new PillButton(),patchCopyPathBtn=new PillButton(),patchDryBtn=new PillButton(),patchApplyBtn=new PillButton(),patchRestoreBtn=new PillButton();
  readonly TextBox patchOutput=new TextBox();
  DarkVScrollBar patchOutputScroll;
  System.Windows.Forms.Timer patchCopyFlashTimer;
  readonly ToolTip patchPathTip=Theme.CreateToolTip(8000);

  readonly Dictionary<PatchTargetId,PatchTargetStatus> patchStatuses=new Dictionary<PatchTargetId,PatchTargetStatus>();
  readonly Dictionary<PatchTargetId,string> patchSummaries=new Dictionary<PatchTargetId,string>();
  readonly List<string> patchCopyPaths=new List<string>();
  PatchTargetId patchTarget=PatchTargetId.Antigravity;
  PatchBusyKind patchBusyKind=PatchBusyKind.None;
  bool patchBusy=>patchBusyKind!=PatchBusyKind.None;
  bool patchScanned,patchScanLang,patchPathExpanded,patchCanCopyPath,patchCanResetPath;
  Color patchDotColor=Theme.Muted;
  CancellationTokenSource patchCts;
  string patchLayoutKey,patchFullPath="";
  int patchLayoutNeed=PageBottom-HeaderH;

  partial void ConfigurePatchOptionsForTests(ref PatchScanOptions scan,ref PatchExecutionOptions exec);
  partial void ConfirmPatchActionForTests(bool isRestore,string summary,ref bool? decision);

  bool ConfirmPatchConsequences(PatchTargetStatus st,PatchRuleSummary rule,bool isRestore) {
   var lines=new List<string>();
   lines.Add(isRestore?L.T("Восстановить оригинальный файл из резервной копии?"):L.T("Применить патч к файлу приложения?"));
   lines.Add("");
   lines.Add(L.T("Цель: ")+st.DisplayName+(string.IsNullOrWhiteSpace(st.TargetPath)?"":"\n"+st.TargetPath));
   if(!isRestore&&rule!=null)lines.Add(L.T("Правило: ")+rule.RuleId);
   if(!isRestore&&st.SignatureState==PatchSignatureState.Valid)lines.Add(L.T("Цифровая подпись: изменение файла нарушит цифровую подпись Authenticode."));
   lines.Add(L.T("Права: если файл находится в защищённой папке, Windows запросит UAC."));
   lines.Add(isRestore
    ?L.T("Обратимость: текущий файл будет заменён проверенным оригиналом из хранилища.")
    :L.T("Резервная копия: оригинал сохраняется в хранилище AGDNS и может быть возвращён кнопкой «Восстановить оригинал»."));
   string summary=string.Join("\n",lines);
   bool? decision=null;
   ConfirmPatchActionForTests(isRestore,summary,ref decision);
   if(decision.HasValue)return decision.Value;
   if(!windowSession.Interactive)return true;
   return MessageBox.Show(this,summary,isRestore?L.T("Восстановить оригинал"):L.T("Применить патч"),MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
  }

  IReadOnlyDictionary<PatchTargetId,string> BuildPatchPathOverrides() {
   var map=new Dictionary<PatchTargetId,string>();
   if(!string.IsNullOrWhiteSpace(settings.PatchAntigravityPath))map[PatchTargetId.Antigravity]=settings.PatchAntigravityPath;
   if(!string.IsNullOrWhiteSpace(settings.PatchIdePath))map[PatchTargetId.AntigravityIde]=settings.PatchIdePath;
   if(!string.IsNullOrWhiteSpace(settings.PatchCliPath))map[PatchTargetId.CliAgy]=settings.PatchCliPath;
   if(!string.IsNullOrWhiteSpace(settings.PatchClaudeCliPath))map[PatchTargetId.ClaudeCli]=settings.PatchClaudeCliPath;
   if(!string.IsNullOrWhiteSpace(settings.PatchClaudeDesktopPath))map[PatchTargetId.ClaudeDesktop]=settings.PatchClaudeDesktopPath;
   return map;
  }

  string GetSavedPatchPath(PatchTargetId id)=>id switch{
   PatchTargetId.Antigravity=>settings.PatchAntigravityPath,
   PatchTargetId.AntigravityIde=>settings.PatchIdePath,
   PatchTargetId.CliAgy=>settings.PatchCliPath,
   PatchTargetId.ClaudeCli=>settings.PatchClaudeCliPath,
   PatchTargetId.ClaudeDesktop=>settings.PatchClaudeDesktopPath,
   _=>""
  };

  void SetSavedPatchPath(PatchTargetId id,string path) {
   string clean=path??"";
   switch(id){
    case PatchTargetId.Antigravity:settings.PatchAntigravityPath=clean;break;
    case PatchTargetId.AntigravityIde:settings.PatchIdePath=clean;break;
    case PatchTargetId.CliAgy:settings.PatchCliPath=clean;break;
    case PatchTargetId.ClaudeCli:settings.PatchClaudeCliPath=clean;break;
    case PatchTargetId.ClaudeDesktop:settings.PatchClaudeDesktopPath=clean;break;
   }
   SaveSettings();
  }

  bool HasPatchScanTestOverride() {
   PatchScanOptions s=null;PatchExecutionOptions e=null;
   ConfigurePatchOptionsForTests(ref s,ref e);
   return s!=null;
  }

  PatchScanOptions BuildPatchScanOptions() {
   PatchScanOptions s=null;PatchExecutionOptions e=null;
   ConfigurePatchOptionsForTests(ref s,ref e);
   if(s!=null)return s;
   var ov=BuildPatchPathOverrides();
   return ov.Count>0?new PatchScanOptions{TargetPathOverrides=ov}:null;
  }

  PatchExecutionOptions BuildPatchExecutionOptions() {
   PatchScanOptions s=null;PatchExecutionOptions e=null;
   ConfigurePatchOptionsForTests(ref s,ref e);
   if(e!=null)return e;
   var ov=BuildPatchPathOverrides();
   return ov.Count>0?new PatchExecutionOptions{TargetPathOverrides=ov}:null;
  }

  void BuildPatch(Panel pg) {
   int pad=Theme.ContentInset,cw=W-2*pad,iw=cw-2*pad;
   patchTargetSel.Bounds=new Rectangle(pad,4,cw,34);
   patchTargetSel.Font=Theme.F(8.2f,true);
   patchTargetSel.Items=PatchTargets.Select(id=>PatchTargetCatalog.Get(id).DisplayName).ToArray();
   patchTargetSel.Tips=new[]{
    L.T("Основной процесс Antigravity (language_server.exe)."),
    L.T("Настольный редактор Antigravity IDE (out/main.js)."),
    L.T("Консольная утилита agy CLI."),
    L.T("Безопасный патч конфигурации Claude CLI (settings.json): отключение телеметрии и лишнего трафика."),
    L.T("Безопасный патч конфигурации Claude Desktop (claude_desktop_config.json): отключение телеметрии.")
   };
   patchTargetSel.SelectedIndex=0;
   patchTargetSel.SelectedIndexChanged+=(_,__)=>{
    patchTarget=PatchTargets[Math.Clamp(patchTargetSel.SelectedIndex,0,PatchTargets.Length-1)];
    patchRuleSelect.SetSelectedSilently(-1);
    RenderPatchTarget();
    if(!patchScanned&&!patchBusy&&(windowSession.Interactive||HasPatchScanTestOverride()))_=ScanPatchAsync();
   };
   pg.Controls.Add(patchTargetSel);

   patchStatusCard=Card(pg,pad,46,cw,138);
   patchStatusDot.Bounds=new Rectangle(pad,16,10,10);patchStatusDot.BackColor=Color.Transparent;
   patchStatusDot.Paint+=(_,e)=>{
    e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
    float d=Math.Min(patchStatusDot.Width,patchStatusDot.Height)-2;
    using(var b=new SolidBrush(patchDotColor))e.Graphics.FillEllipse(b,1,(patchStatusDot.Height-d)/2f,d,d);
   };
   patchStatusCard.Controls.Add(patchStatusDot);
   patchBadge.Bounds=new Rectangle(pad+16,10,iw-142,22);patchBadge.Font=Theme.F(8.8f,true);patchBadge.BackColor=Color.Transparent;patchBadge.TextAlign=ContentAlignment.MiddleLeft;patchBadge.AutoEllipsis=true;patchBadge.UseMnemonic=false;patchStatusCard.Controls.Add(patchBadge);
   BtnAsync(patchStatusCard,patchScanBtn,L.T("Проверить"),new Rectangle(pad+iw-108,10,108,28),Theme.Raised,async()=>{await ScanPatchAsync();});
   patchScanBtn.Font=Theme.F(7.8f,true);patchScanBtn.Icon=IconKind.Refresh;
   patchVer.Bounds=new Rectangle(pad,44,iw,18);patchVer.Font=Theme.FontBody(true);patchVer.ForeColor=Theme.Text;patchVer.BackColor=Color.Transparent;patchVer.UseMnemonic=false;patchStatusCard.Controls.Add(patchVer);
   patchCompat.Bounds=new Rectangle(pad,64,iw,32);patchCompat.Font=Theme.FontSupport();patchCompat.ForeColor=Theme.Muted;patchCompat.BackColor=Color.Transparent;patchCompat.UseMnemonic=false;patchStatusCard.Controls.Add(patchCompat);

   patchPathToggle.Text=L.T("Путь и файл ▸");patchPathToggle.AutoSize=false;patchPathToggle.Bounds=new Rectangle(pad,96,iw,20);
   patchPathToggle.Font=Theme.FontMeta();patchPathToggle.TextAlign=ContentAlignment.MiddleLeft;
   patchPathToggle.LinkColor=Theme.Muted;patchPathToggle.ActiveLinkColor=Theme.Text;patchPathToggle.VisitedLinkColor=Theme.Muted;
   patchPathToggle.LinkBehavior=LinkBehavior.HoverUnderline;patchPathToggle.BackColor=Color.Transparent;patchPathToggle.UseMnemonic=false;
   patchPathToggle.LinkClicked+=(_,__)=>{patchPathExpanded=!patchPathExpanded;UpdatePatchButtons();patchLayoutKey=null;if(IsHandleCreated)FitServiceViewport();};
   patchStatusCard.Controls.Add(patchPathToggle);

   patchPath.Bounds=new Rectangle(pad,118,iw-100,24);patchPath.Font=Theme.FontMeta();patchPath.ForeColor=Theme.Muted;patchPath.BackColor=Color.Transparent;patchPath.TextAlign=ContentAlignment.MiddleLeft;patchPath.AutoEllipsis=true;patchPath.UseMnemonic=false;patchPath.Visible=false;
   patchPath.Disposed+=(_,__)=>patchPathTip.Dispose();
   patchStatusCard.Controls.Add(patchPath);

   patchCopySelect.Bounds=new Rectangle(pad,118,iw-100,28);patchCopySelect.Font=Theme.FontMeta();patchCopySelect.Visible=false;
   patchCopySelect.SelectedIndexChanged+=async(_,__)=>{await OnPatchCopySelectedAsync();};
   patchStatusCard.Controls.Add(patchCopySelect);

   Btn(patchStatusCard,patchBrowseBtn,L.T("Обзор"),new Rectangle(pad+iw-94,118,64,24),Theme.Raised,ChoosePatchTargetPath);
   patchBrowseBtn.Font=Theme.FontMeta();patchBrowseBtn.ForeColor=Theme.Text;patchBrowseBtn.Visible=false;
   patchPathTip.SetToolTip(patchBrowseBtn,L.T("Указать файл или папку вручную"));

   BtnAsync(patchStatusCard,patchResetPathBtn,"×",new Rectangle(pad+iw-122,118,24,24),Theme.Raised,async()=>{await ResetPatchTargetPathAsync();});
   patchResetPathBtn.Font=Theme.FontSecondary();patchResetPathBtn.ForeColor=Theme.Muted;patchResetPathBtn.Visible=false;
   patchResetPathBtn.AccessibleName=L.T("Вернуть автопоиск");
   patchPathTip.SetToolTip(patchResetPathBtn,L.T("Вернуть автопоиск"));

   Btn(patchStatusCard,patchCopyPathBtn,"",new Rectangle(pad+iw-24,118,24,24),Theme.Raised,CopyPatchPath);
   patchCopyPathBtn.Icon=IconKind.Copy;patchCopyPathBtn.Font=Theme.FontMeta();patchCopyPathBtn.ForeColor=Theme.Text;patchCopyPathBtn.Visible=false;
   patchCopyPathBtn.AccessibleName=L.T("Копировать путь");
   patchPathTip.SetToolTip(patchCopyPathBtn,L.T("Копировать путь"));
   patchCopyPathBtn.Disposed+=(_,__)=>{patchCopyFlashTimer?.Stop();patchCopyFlashTimer?.Dispose();patchCopyFlashTimer=null;};

   patchActionCard=Card(pg,pad,192,cw,138);
   patchRuleCap.Bounds=new Rectangle(pad,10,iw,14);patchRuleCap.Font=Theme.FontSection();patchRuleCap.ForeColor=Theme.Muted;patchRuleCap.BackColor=Color.Transparent;patchRuleCap.UseMnemonic=false;patchRuleCap.Text=L.T("ПРАВИЛО ПАТЧА");patchActionCard.Controls.Add(patchRuleCap);
   patchRuleSelect.Bounds=new Rectangle(pad,28,iw,34);patchRuleSelect.Font=Theme.FontSupport(true);
   patchRuleSelect.SelectedIndexChanged+=(_,__)=>{UpdatePatchButtons();patchLayoutKey=null;if(IsHandleCreated)FitServiceViewport();};
   patchActionCard.Controls.Add(patchRuleSelect);
   BtnAsync(patchActionCard,patchApplyBtn,L.T("Применить патч"),new Rectangle(pad,12,iw,34),Theme.Accent,async()=>{await ApplyPatchAsync();});
   patchApplyBtn.Font=Theme.FontBody(true);patchApplyBtn.Icon=IconKind.Patch;
   int secW=(iw-8)/2;
   BtnAsync(patchActionCard,patchDryBtn,L.T("Анализ"),new Rectangle(pad,52,secW,32),Theme.Raised,async()=>{await DryRunPatchAsync();});
   BtnAsync(patchActionCard,patchRestoreBtn,L.T("Восстановить оригинал"),new Rectangle(pad+secW+8,52,iw-secW-8,32),Theme.Raised,async()=>{await RestorePatchAsync();});
   patchDryBtn.Font=patchRestoreBtn.Font=Theme.FontSecondary();
   patchDryBtn.Icon=IconKind.Search;patchRestoreBtn.Icon=IconKind.Refresh;
   patchNote.Bounds=new Rectangle(pad,90,iw,44);patchNote.Font=Theme.FontMeta();patchNote.ForeColor=Theme.Muted;patchNote.BackColor=Color.Transparent;patchNote.UseMnemonic=false;
   patchActionCard.Controls.Add(patchNote);

   patchOutputCard=Card(pg,pad,338,cw,120);
   patchOutputCap.Bounds=new Rectangle(pad,10,iw,14);patchOutputCap.Font=Theme.FontSection();patchOutputCap.ForeColor=Theme.Muted;patchOutputCap.BackColor=Color.Transparent;patchOutputCap.UseMnemonic=false;patchOutputCap.Text=L.T("ТЕХНИЧЕСКИЕ ПОДРОБНОСТИ");patchOutputCard.Controls.Add(patchOutputCap);
   patchOutput.Multiline=true;patchOutput.ReadOnly=true;patchOutput.ScrollBars=ScrollBars.None;patchOutput.WordWrap=true;patchOutput.BorderStyle=BorderStyle.None;
   patchOutput.BackColor=Theme.Card;patchOutput.ForeColor=Theme.LogText;var monoFont=Theme.FontMono(8.25f);patchOutput.Font=monoFont;patchOutput.Disposed+=(_,__)=>monoFont.Dispose();
   patchOutput.HandleCreated+=(_,__)=>{SendMessage(patchOutput.Handle,0x00D3,(IntPtr)3,(IntPtr)((4<<16)|4));};
   patchOutput.Bounds=new Rectangle(pad,28,iw,78);patchOutput.TabStop=false;
   patchOutputCard.Controls.Add(patchOutput);
   patchOutputScroll=DarkVScrollBar.Attach(patchOutput);
   patchOutput.HandleCreated+=(_,__)=>patchOutputScroll?.SyncFromTarget();
   patchOutputCard.Controls.Add(patchOutputScroll);

   RenderPatchTarget();
  }

  void CopyPatchPath() {
   if(string.IsNullOrWhiteSpace(patchFullPath))return;
   try{Clipboard.SetText(patchFullPath);}catch{return;}
   patchCopyPathBtn.SetFill(Theme.StatusGoodBg);
   patchCopyPathBtn.ForeColor=Theme.Green;
   patchPathTip.SetToolTip(patchCopyPathBtn,L.T("Скопировано"));
   patchCopyFlashTimer?.Stop();patchCopyFlashTimer?.Dispose();
   patchCopyFlashTimer=new System.Windows.Forms.Timer{Interval=1400};
   patchCopyFlashTimer.Tick+=(_,__)=>{
    patchCopyFlashTimer?.Stop();patchCopyFlashTimer?.Dispose();patchCopyFlashTimer=null;
    if(!patchCopyPathBtn.IsDisposed){
     patchCopyPathBtn.SetFill(Theme.Soft);
     patchCopyPathBtn.ForeColor=Theme.Text;
     patchPathTip.SetToolTip(patchCopyPathBtn,L.T("Копировать путь"));
    }
   };
   patchCopyFlashTimer.Start();
  }

  void ChoosePatchTargetPath() {
   if(patchBusy||!windowSession.Interactive)return;
   string targetFile=Path.GetFileName(PatchTargetCatalog.Get(patchTarget).RelativeBinaryHint);
   string filter=patchTarget switch{
    PatchTargetId.Antigravity=>"Antigravity (language_server*.exe;Antigravity.exe)|language_server.exe;language_server_windows_x64.exe;Antigravity.exe|"+L.T("Все файлы")+" (*.*)|*.*",
    PatchTargetId.AntigravityIde=>"Antigravity IDE (main.js;Antigravity IDE.exe)|main.js;Antigravity IDE.exe;Antigravity.exe|"+L.T("Все файлы")+" (*.*)|*.*",
    PatchTargetId.ClaudeCli=>"Claude CLI (settings.json)|settings.json|"+L.T("Все файлы")+" (*.*)|*.*",
    PatchTargetId.ClaudeDesktop=>"Claude Desktop (claude_desktop_config.json)|claude_desktop_config.json|"+L.T("Все файлы")+" (*.*)|*.*",
    _=>targetFile+"|"+targetFile+"|"+L.T("Все файлы")+" (*.*)|*.*"
   };
   using var dlg=new OpenFileDialog{
    Title=L.F("Выберите файл {0}",targetFile),
    Filter=filter,
    CheckFileExists=true,
    RestoreDirectory=true
   };
   if(!string.IsNullOrWhiteSpace(patchFullPath)){
    try{
     string d=Path.GetDirectoryName(patchFullPath);
     if(!string.IsNullOrEmpty(d)&&Directory.Exists(d))dlg.InitialDirectory=d;
    }catch{}
   }
   if(dlg.ShowDialog(this)!=DialogResult.OK)return;
   if(!PatchScanner.ResolveUserTargetPath(patchTarget,dlg.FileName,out string resolved,out string err)){
    patchSummaries[patchTarget]=err;
    RenderPatchTarget();
    return;
   }
   patchSummaries.Remove(patchTarget);
   SetSavedPatchPath(patchTarget,resolved);
   Log("Patch custom target ("+patchTarget+"): "+resolved);
   _=ScanPatchTargetAsync(patchTarget);
  }

  async Task ResetPatchTargetPathAsync() {
   if(patchBusy||IsDisposed)return;
   patchSummaries.Remove(patchTarget);
   SetSavedPatchPath(patchTarget,"");
   Log("Patch target reset to auto ("+patchTarget+")");
   await ScanPatchTargetAsync(patchTarget);
  }

  async Task OnPatchCopySelectedAsync() {
   if(patchBusy||IsDisposed)return;
   int idx=patchCopySelect.SelectedIndex;
   if(idx<0||idx>=patchCopyPaths.Count)return;
   string chosen=patchCopyPaths[idx];
   if(string.Equals(chosen,CurrentPatchStatus?.TargetPath,StringComparison.OrdinalIgnoreCase))return;
   patchSummaries.Remove(patchTarget);
   SetSavedPatchPath(patchTarget,chosen);
   Log("Patch target switched ("+patchTarget+"): "+chosen);
   await ScanPatchTargetAsync(patchTarget);
  }

  void OnPatchTabEntered() {
   RelabelPatchPage();
   if(!patchScanned&&(windowSession.Interactive||HasPatchScanTestOverride()))_=ScanPatchAsync();
  }

  int LayoutPatch() {
   if(patchStatusCard==null)return PageBottom-HeaderH;
   float s=LayoutScale;int R(float v)=>(int)Math.Round(v*s);
   var page=pages[TabPatch];
   int margin=R(Theme.ContentInset);
   int cardW=Math.Max(1,patchStatusCard.Width);
   int pad=R(Theme.ContentInset);
   int iw=Math.Max(1,cardW-2*pad);
   bool showRule=patchRuleSelect.Visible;
   bool showPathBlock=patchPathExpanded;
   bool showCopy=showPathBlock&&patchCanCopyPath;
   bool showReset=showPathBlock&&patchCanResetPath;
   bool showCopyDrop=patchCopyPaths.Count>1;
   bool showNote=!string.IsNullOrWhiteSpace(patchNote.Text);
   int scroll=page.AutoScrollPosition.Y;
   string key=cardW+"|"+page.ClientSize.Height+"|"+scroll+"|"+s+"|"+(showRule?1:0)+"|"+(showPathBlock?1:0)+"|"+(showCopy?1:0)+"|"+(showReset?1:0)+"|"+(showCopyDrop?1:0)+"|"+(patchApplyBtn.Visible?1:0)+"|"+(showNote?1:0)+"|"+patchScanBtn.Text.GetHashCode()+"|"+patchBrowseBtn.Text.GetHashCode()+"|"+patchDryBtn.Text.GetHashCode()+"|"+patchRestoreBtn.Text.GetHashCode()+"|"+patchVer.Text.GetHashCode()+"|"+patchCompat.Text.GetHashCode()+"|"+patchNote.Text.GetHashCode()+"|"+patchOutput.Text.GetHashCode();
   if(key==patchLayoutKey)return patchLayoutNeed;

   int Fit(Label l,int width,int minH)=>Math.Max(minH,Math.Max(l.GetPreferredSize(new Size(Math.Max(1,width),0)).Height,TextRenderer.MeasureText(l.Text??"",l.Font,new Size(Math.Max(1,width),int.MaxValue/4),TextFormatFlags.WordBreak).Height+2));
   int scanPref=patchScanBtn.PreferredWidth()-R(24);
   int scanW=Math.Max(R(96),Math.Min(Math.Max(R(96),iw/2),scanPref));
   int scanH=R(28);
   int dotSz=R(8);
   int copySz=R(24);
   int resetSz=R(24);
   int browseTextW=TextRenderer.MeasureText(patchBrowseBtn.Text??"",patchBrowseBtn.Font,Size.Empty,TextFormatFlags.SingleLine|TextFormatFlags.NoPadding).Width;
   int browseW=Math.Max(R(56),Math.Min(R(88),browseTextW+R(18)));
   int rightBtnsW=browseW+(showCopy?copySz+R(4):0)+(showReset?resetSz+R(4):0)+R(6);
   int pathAvailW=Math.Max(R(60),iw-rightBtnsW);
   int pathRowH=showCopyDrop?R(28):Math.Max(R(22),copySz);
   int verH=Fit(patchVer,iw,R(18));
   int compatH=Fit(patchCompat,iw,R(18));
   int noteH=showNote?Fit(patchNote,iw,R(18)):0;

   patchTargetSel.SetBounds(margin,R(4)+scroll,cardW,R(34));
   int verY=R(10)+scanH+R(6);
   int compatY=verY+verH+R(3);
   int toggleY=compatY+compatH+R(4),toggleH=R(18);
   int pathY=toggleY+toggleH+R(4);
   int statusH=showPathBlock?pathY+pathRowH+R(10):toggleY+toggleH+R(8);
   patchStatusCard.SetBounds(margin,R(46)+scroll,cardW,statusH);
   patchStatusDot.SetBounds(pad,R(10)+(scanH-dotSz)/2,dotSz,dotSz);
   patchBadge.SetBounds(pad+dotSz+R(6),R(10)+(scanH-R(22))/2,Math.Max(1,iw-dotSz-R(10)-scanW),R(22));
   patchScanBtn.SetBounds(pad+Math.Max(0,iw-scanW),R(10),scanW,scanH);
   patchVer.SetBounds(pad,verY,iw,verH);
   patchCompat.SetBounds(pad,compatY,iw,compatH);
   patchPathToggle.Text=patchPathExpanded?L.T("Скрыть путь и файл ▾"):L.T("Путь и файл ▸");
   patchPathToggle.SetBounds(pad,toggleY,iw,toggleH);

   patchPath.Visible=showPathBlock&&!showCopyDrop;
   patchCopySelect.Visible=showPathBlock&&showCopyDrop;
   patchBrowseBtn.Visible=showPathBlock;
   patchCopyPathBtn.Visible=showCopy;
   patchResetPathBtn.Visible=showReset;

   if(showPathBlock){
    if(showCopyDrop){
     patchCopySelect.SetBounds(pad,pathY,pathAvailW,pathRowH);
    }else{
     patchPath.Text=CompactPatchPath(patchFullPath,patchPath.Font,pathAvailW);
     patchPath.SetBounds(pad,pathY,pathAvailW,pathRowH);
    }
    int rx=pad+iw;
    patchCopyPathBtn.SetBounds(rx-copySz,pathY+(pathRowH-copySz)/2,copySz,copySz);
    if(showCopy)rx-=copySz+R(4);
    rx-=browseW;
    patchBrowseBtn.SetBounds(rx,pathY+(pathRowH-copySz)/2,browseW,copySz);
    if(showReset){rx-=resetSz+R(4);patchResetPathBtn.SetBounds(rx,pathY+(pathRowH-copySz)/2,resetSz,copySz);}
   }

   int y=R(46)+statusH+R(8);
   int ay=R(12);
   if(showRule){
    patchRuleCap.SetBounds(pad,R(10),iw,R(14));
    patchRuleSelect.SetBounds(pad,R(28),iw,R(34));
    ay=R(28)+R(34)+R(8);
   }
   int applyH=patchApplyBtn.Visible?R(34):0,secH=R(32);
   int secY=patchApplyBtn.Visible?ay+applyH+R(6):ay;
   int noteY=secY+secH+R(6);
   int actionH=showNote?noteY+noteH+R(10):secY+secH+R(10);
   patchActionCard.SetBounds(margin,y+scroll,cardW,actionH);
   patchApplyBtn.SetBounds(pad,ay,iw,applyH);
   int dryPref=patchDryBtn.PreferredWidth()-R(24);
   int dryW=Math.Max(R(92),Math.Min(Math.Max(R(92),(int)(iw*0.38f)),dryPref));
   int restoreW=Math.Max(1,iw-dryW-R(8));
   patchDryBtn.SetBounds(pad,secY,dryW,secH);
   patchRestoreBtn.SetBounds(pad+dryW+R(8),secY,restoreW,secH);
   patchNote.Visible=showNote;
   if(showNote)patchNote.SetBounds(pad,noteY,iw,noteH);

   y+=actionH+R(8);
   int minBodyH=R(116);
   int room=page.ClientSize.Height-y-R(6);
   int outH=Math.Max(minBodyH,room);
   patchOutputCard.SetBounds(margin,y+scroll,cardW,outH);
   patchOutputCap.SetBounds(pad,R(10),iw,R(14));

   int outTop=R(28),outBoxH=Math.Max(R(60),outH-outTop-R(10));
   patchOutput.Visible=true;
   patchOutput.SetBounds(pad,outTop,iw,outBoxH);
   patchOutputScroll?.SyncFromTarget();
   if(patchOutputScroll!=null){
    if(patchOutputScroll.Visible){
     int sbW=R(10),sbGap=R(4);
     patchOutput.SetBounds(pad,outTop,Math.Max(1,iw-sbW-sbGap),outBoxH);
     patchOutputScroll.SetBounds(pad+iw-sbW,outTop,sbW,outBoxH);
     patchOutputScroll.SyncFromTarget();
    }else{
     patchOutputScroll.SetBounds(pad+iw,outTop,R(10),outBoxH);
    }
   }
   patchLayoutKey=key;
   return patchLayoutNeed=y+outH+R(6);
  }

  PatchTargetStatus CurrentPatchStatus=>patchStatuses.TryGetValue(patchTarget,out var st)?st:null;

  PatchRuleSummary SelectedPatchRule {
   get{
    var st=CurrentPatchStatus;
    if(st==null||st.AvailableRules.IsDefaultOrEmpty)return null;
    int idx=patchRuleSelect.SelectedIndex;
    return idx>=0&&idx<st.AvailableRules.Length?st.AvailableRules[idx]:st.AvailableRules[0];
   }
  }

  static Color PatchBadgeColor(PatchState state)=>state switch{
   PatchState.Patched=>Theme.Green,
   PatchState.ExternalPatch=>Theme.Amber,
   PatchState.StaleAfterUpdate=>Theme.Amber,
   PatchState.IncompatibleVersion=>Theme.Amber,
   PatchState.RecoveryNeeded=>Theme.Red,
   PatchState.Unpatched=>Theme.AccentHover,
   _=>Theme.Muted
  };

  static string SignatureLabel(PatchSignatureState sig)=>sig switch{
   PatchSignatureState.Valid=>L.T("подтверждена"),
   PatchSignatureState.InvalidOrTampered=>L.T("нарушена"),
   PatchSignatureState.NotSigned=>L.T("отсутствует"),
   _=>L.T("не применимо")
  };

  void SetPatchStatusBadge(string text,Color color){
   patchBadge.Text=text;
   patchBadge.ForeColor=color;
   patchDotColor=color;
   patchStatusDot.Invalidate();
  }

  void RenderPatchTarget() {
   string prevRuleId=SelectedPatchRule?.RuleId;
   var st=CurrentPatchStatus;
   patchRuleSelect.Items.Clear();

   if(patchBusyKind==PatchBusyKind.Scanning){
    SetPatchStatusBadge(L.T("Проверка файлов…"),Theme.AccentHover);
   }else if(patchBusyKind==PatchBusyKind.DryRun){
    SetPatchStatusBadge(L.T("Анализ файла…"),Theme.AccentHover);
   }else if(patchBusyKind==PatchBusyKind.Applying){
    SetPatchStatusBadge(L.T("Применение патча…"),Theme.AccentHover);
   }else if(patchBusyKind==PatchBusyKind.Restoring){
    SetPatchStatusBadge(L.T("Восстановление…"),Theme.AccentHover);
   }

   bool hasMultiCopies=false;
   patchCopyPaths.Clear();
   patchCopySelect.Items.Clear();

   if(st==null){
    if(patchBusyKind==PatchBusyKind.None){
     SetPatchStatusBadge(patchScanned?(L.En?"App not found":"Не найдено"):L.T("Не проверено"),Theme.Muted);
    }
    patchVer.Text=PatchTargetCatalog.Get(patchTarget).DisplayName;
    patchFullPath=PatchTargetCatalog.Get(patchTarget).RelativeBinaryHint;
    patchPath.Text=patchFullPath;
    patchPathTip.SetToolTip(patchPath,patchFullPath);
    patchCompat.Text=L.T("Открытие вкладки запускает безопасную проверку без записи на диск.");
    patchRuleCap.Visible=patchRuleSelect.Visible=false;
    patchRuleSelect.Items.Add(L.T("Нет доступных правил"));
    patchRuleSelect.SetSelectedSilently(0);
    patchCopySelect.Visible=false;patchPath.Visible=patchPathExpanded;
    patchResetPathBtn.Visible=patchPathExpanded&&!string.IsNullOrWhiteSpace(GetSavedPatchPath(patchTarget));
    patchOutput.Text=patchSummaries.TryGetValue(patchTarget,out string idleSum)&&!string.IsNullOrEmpty(idleSum)
     ?idleSum
     :L.T("Нажмите «Анализ» для предпросмотра смещений и SHA-256 без записи на диск.");
   }else{
    if(patchBusyKind==PatchBusyKind.None){
     bool locked=st.State==PatchState.Unpatched&&patchInUse.TryGetValue(st.TargetId,out bool iu)&&iu;
     if(locked)SetPatchStatusBadge(L.En?"Close app to patch":"Закройте программу",Theme.Amber);
     else SetPatchStatusBadge(PatcherMessages.StateLabel(st.State),PatchBadgeColor(st.State));
    }
    bool hasPath=!string.IsNullOrWhiteSpace(st.TargetPath);
    patchFullPath=hasPath?st.TargetPath:L.T("Путь не найден")+" ("+PatchTargetCatalog.Get(patchTarget).RelativeBinaryHint+")";
    patchPathTip.SetToolTip(patchPath,patchFullPath);

    if(st.State==PatchState.NotInstalled){
     patchVer.Text=st.DisplayName;
    }else{
     string ver=string.IsNullOrWhiteSpace(st.Version)?L.T("версия не определена"):"v"+st.Version;
     patchVer.Text=st.DisplayName+" · "+ver;
    }

    patchCompat.Text=BuildLevel1Explanation(st,patchInUse.TryGetValue(st.TargetId,out bool isLocked)&&isLocked);

    // Multi-instance selector when 2+ copies exist on disk.
    if(!st.AdditionalPaths.IsDefaultOrEmpty&&st.AdditionalPaths.Length>0){
     hasMultiCopies=true;
     if(hasPath)patchCopyPaths.Add(st.TargetPath);
     foreach(string p in st.AdditionalPaths)if(!patchCopyPaths.Contains(p,StringComparer.OrdinalIgnoreCase))patchCopyPaths.Add(p);
     foreach(string p in patchCopyPaths)patchCopySelect.Items.Add(CompactPatchPath(p,patchCopySelect.Font,200));
     patchCopySelect.SetSelectedSilently(hasPath?0:-1);
     patchCopySelect.Detail=i=>i==0?(st.Version!=null?"v"+st.Version:"—",Theme.Muted):("",Theme.Muted);
     patchPathTip.SetToolTip(patchCopySelect,patchFullPath);
    }
    patchCopySelect.Visible=patchPathExpanded&&hasMultiCopies;
    patchPath.Visible=patchPathExpanded&&!hasMultiCopies;
    patchResetPathBtn.Visible=patchPathExpanded&&(st.IsCustomPath||!string.IsNullOrWhiteSpace(GetSavedPatchPath(patchTarget)));

    if(st.AvailableRules.IsDefaultOrEmpty){
     patchRuleCap.Visible=patchRuleSelect.Visible=false;
     patchRuleSelect.Items.Add(L.T("Нет подтверждённого правила"));
     patchRuleSelect.SetSelectedSilently(0);
    }else{
     bool showRulePicker=st.AvailableRules.Length>1;
     patchRuleCap.Visible=patchRuleSelect.Visible=showRulePicker;
     foreach(var r in st.AvailableRules)patchRuleSelect.Items.Add(L.T(r.DisplayName)+(r.Compatible?"":L.T(" · несовместимо")));
     int activeIdx=!string.IsNullOrWhiteSpace(prevRuleId)?st.AvailableRules.ToList().FindIndex(r=>r.RuleId==prevRuleId):-1;
     if(activeIdx<0&&!string.IsNullOrWhiteSpace(st.ActiveRuleId))activeIdx=st.AvailableRules.ToList().FindIndex(r=>r.RuleId==st.ActiveRuleId);
     if(activeIdx<0)activeIdx=st.AvailableRules.ToList().FindIndex(r=>r.Compatible);
     patchRuleSelect.SetSelectedSilently(activeIdx<0?0:activeIdx);
    }

    if(patchSummaries.TryGetValue(patchTarget,out string cachedSum)&&!string.IsNullOrEmpty(cachedSum)){
     patchOutput.Text=cachedSum;
    }else{
     patchOutput.Text=FormatLevel3TechnicalDetails(st);
    }
   }
   UpdatePatchButtons();
   patchLayoutKey=null;
   if(IsHandleCreated)FitServiceViewport();
  }

  static string BuildLevel1Explanation(PatchTargetStatus st,bool inUse=false) {
   if(st==null)return "";
   if(st.State==PatchState.Unpatched&&inUse){
    return L.En
     ?st.DisplayName+" is running right now (file is locked). Close it completely, then click Apply patch."
     :st.DisplayName+" сейчас запущен (файл занят). Закройте программу полностью и нажмите «Применить патч».";
   }
   return st.State switch{
    PatchState.Unpatched=>st.UpdatedSinceLastPatch
     ?L.T("Приложение обновилось с момента прошлого патча; новая сборка готова к применению.")
     :L.T("Оригинальный файл готов к патчу. Перед изменением создаётся резервная копия."),
    PatchState.Patched=>L.En?"Patched · Safe to open "+st.DisplayName+".":"Патч применён · Можно открывать "+st.DisplayName+".",
    PatchState.ExternalPatch=>st.ExternalBackupState==PatchExternalBackupState.VerifiedOriginal
     ?(L.En?"Already patched externally · Safe to open "+st.DisplayName+" (verified backup available).":"Патч применён вне AI DNS · Можно открывать "+st.DisplayName+" (есть проверенная копия).")
     :(L.En?"Already patched externally · Safe to open "+st.DisplayName+".":"Патч применён вне AI DNS · Можно открывать "+st.DisplayName+"."),
    PatchState.NotInstalled=>st.IsCustomPath
     ?L.T("Выбранный вручную файл не найден. Укажите другой путь или верните автопоиск.")
     :L.T("Приложение не найдено в стандартных папках. Выберите файл вручную кнопкой «Обзор»."),
    PatchState.StaleAfterUpdate=>L.T("Файл изменился после прошлого патча (вероятно, обновился). Откат заблокирован во избежание повреждения."),
    PatchState.RecoveryNeeded=>L.T("Предыдущая операция не завершилась. Нажмите «Восстановить оригинал»."),
    PatchState.IncompatibleVersion=>L.Swap(string.IsNullOrWhiteSpace(st.Message)?PatcherMessages.NoVerifiedRuleMessage:st.Message,L.En),
    _=>L.Swap(st.Message??"",L.En)
   };
  }

  static string PatchExplanation(PatchTargetStatus st) {
   if(st==null)return PatcherMessages.ServerLimitationNote;
   string line=st.State switch{
    PatchState.Unpatched=>st.CanApply
     ?(st.RequiresElevation?L.T("Изменения обратимы; для записи потребуется запрос прав администратора (UAC)."):L.T("Изменения обратимы; исходный файл сохранится в хранилище AI DNS."))
     :L.T("Применение заблокировано: проверьте технические подробности."),
    PatchState.Patched=>st.CanRestore
     ?""
     :L.T("Откат недоступен: резервная копия в хранилище AI DNS отсутствует."),
    PatchState.ExternalPatch=>st.CanRestore
     ?L.T("Откат восстановит оригинал из проверенной внешней резервной копии.")
     :L.T("Применение и откат недоступны: нет проверенной оригинальной резервной копии."),
    PatchState.NotInstalled=>L.T("Укажите файл вручную кнопкой «Обзор» или установите приложение."),
    PatchState.IncompatibleVersion=>L.T("Применение заблокировано политикой проверки совместимости."),
    PatchState.StaleAfterUpdate=>L.T("Откат недоступен: резервная копия относится к прежней сборке."),
    PatchState.RecoveryNeeded=>st.CanRestore
     ?L.T("Доступно безопасное восстановление из проверенной резервной копии.")
     :L.T("Автоматический откат невозможен: резервная копия в хранилище не найдена."),
    _=>PatcherMessages.ServerLimitationNote
   };
   return line;
  }

  static string ExternalBackupDescription(PatchTargetStatus st) {
   if(st==null)return L.T("не найдена");
   string name=string.IsNullOrWhiteSpace(st.ExternalBackupPath)?"":Path.GetFileName(st.ExternalBackupPath);
   return st.ExternalBackupState switch{
    PatchExternalBackupState.VerifiedOriginal=>L.F("проверена ({0}, совпадает с оригиналом)",name),
    PatchExternalBackupState.AlreadyPatched=>L.F("содержит патч ({0}, непригодна для отката)",name),
    PatchExternalBackupState.StaleOrMismatched=>L.F("устарела или от другой сборки ({0})",name),
    PatchExternalBackupState.ReparseRejected=>L.F("отклонена (символическая ссылка: {0})",name),
    PatchExternalBackupState.Unreadable=>L.F("ошибка чтения ({0})",name),
    _=>L.T("не найдена")
   };
  }

  static string FormatLevel3TechnicalDetails(PatchTargetStatus st) {
   if(st==null)return L.T("Нажмите «Анализ» для предпросмотра смещений и SHA-256 без записи на диск.");
   var lines=new List<string>();
   if(!string.IsNullOrWhiteSpace(st.TargetPath)){
    lines.Add(L.T("Путь: ")+st.TargetPath+(st.IsCustomPath?L.T(" (выбран вручную)"):L.T(" (автопоиск)")));
   }else{
    lines.Add(L.T("Путь: не найден"));
   }
   if(!st.AdditionalPaths.IsDefaultOrEmpty&&st.AdditionalPaths.Length>0){
    lines.Add(L.F("Другие копии ({0}): ",st.AdditionalPaths.Length)+string.Join("; ",st.AdditionalPaths));
   }
   if(st.State!=PatchState.NotInstalled){
    string ver=string.IsNullOrWhiteSpace(st.Version)?L.T("не определена"):st.Version+(string.IsNullOrWhiteSpace(st.VersionSource)?"":" ("+st.VersionSource+")");
    lines.Add(L.T("Версия: ")+ver);
    if(!string.IsNullOrWhiteSpace(st.Architecture))lines.Add(L.T("Архитектура: ")+st.Architecture);
    lines.Add(L.T("Подпись: ")+SignatureLabel(st.SignatureState));
    if(!string.IsNullOrWhiteSpace(st.CurrentSha256))lines.Add("SHA-256: "+ShortSha(st.CurrentSha256)+" · "+st.FileSize+" B");
    lines.Add(L.T("Хранилище AI DNS: ")+(st.HasVaultBackup?L.T("есть (")+ShortSha(st.VaultBackupSha256)+")":L.T("нет")));
    lines.Add(L.T("Внешняя копия: ")+ExternalBackupDescription(st));
    if(!st.AvailableRules.IsDefaultOrEmpty){
     foreach(var r in st.AvailableRules){
      lines.Add(L.T("Правило: ")+r.RuleId+" · "+(r.Compatible?L.T("совместимо"):L.Swap(r.CompatibilityNote,L.En)));
     }
    }
   }
   if(!string.IsNullOrWhiteSpace(st.ReasonCode))lines.Add(L.T("Код состояния: ")+st.ReasonCode);
   lines.Add(PatcherMessages.ServerLimitationNote);
   return string.Join("\r\n",lines);
  }

  void UpdatePatchButtons() {
   var st=CurrentPatchStatus;
   var rule=SelectedPatchRule;
   bool canPickRule=!patchBusy&&st!=null&&!st.AvailableRules.IsDefaultOrEmpty&&st.AvailableRules.Length>1;
   bool canApply=!patchBusy&&st!=null&&st.CanApply&&rule!=null&&rule.Compatible;
   bool canInspect=!patchBusy&&st!=null&&st.CanInspect;
   bool canRestore=!patchBusy&&st!=null&&st.CanRestore;
   bool hasPath=st!=null&&!string.IsNullOrWhiteSpace(st.TargetPath)&&st.State!=PatchState.NotInstalled;

   patchTargetSel.Enabled=!patchBusy;
   patchScanBtn.Enabled=!patchBusy;
   patchBrowseBtn.Enabled=!patchBusy&&windowSession.Interactive;
   patchResetPathBtn.Enabled=!patchBusy;
   patchCopySelect.Enabled=!patchBusy;
   patchCanResetPath=st==null?!string.IsNullOrWhiteSpace(GetSavedPatchPath(patchTarget)):(st.IsCustomPath||!string.IsNullOrWhiteSpace(GetSavedPatchPath(patchTarget)));
   patchCanCopyPath=hasPath;
   patchCopyPathBtn.Enabled=hasPath;
   patchRuleSelect.Enabled=canPickRule;

   bool alreadyPatched=st!=null&&(st.State==PatchState.Patched||st.State==PatchState.ExternalPatch);
   if(st!=null&&st.State==PatchState.Patched){
    patchApplyBtn.Text=L.T("Патч применён");
   }else if(st!=null&&st.State==PatchState.ExternalPatch){
    patchApplyBtn.Text=L.T("Патч применён (внешне)");
   }else{
    patchApplyBtn.Text=L.T("Применить патч");
   }
   patchApplyBtn.Visible=!alreadyPatched||canApply;
   patchApplyBtn.Enabled=canApply;
   patchApplyBtn.SetFill(canApply?Theme.Accent:Theme.Disabled);
   patchApplyBtn.ForeColor=canApply?Theme.ActionOn:Theme.Muted;

   patchDryBtn.Enabled=canInspect;
   patchDryBtn.ForeColor=canInspect?Theme.Text:Theme.MutedDim;

   patchRestoreBtn.Enabled=canRestore;
   bool rec=st!=null&&st.State==PatchState.RecoveryNeeded;
   patchRestoreBtn.SetFill(canRestore&&rec?Theme.Red:Theme.Raised);
   patchRestoreBtn.ForeColor=!canRestore?Theme.MutedDim:rec?Theme.ActionOn:Theme.Text;
   patchNote.Text=PatchExplanation(st);
  }

  void RelabelPatchPage() {
   if(patchStatusCard==null)return;
   patchTargetSel.Tips=new[]{
    L.T("Основной процесс Antigravity (language_server.exe)."),
    L.T("Настольный редактор Antigravity IDE (out/main.js)."),
    L.T("Консольная утилита agy CLI."),
    L.T("Безопасный патч конфигурации Claude CLI (settings.json): отключение телеметрии и лишнего трафика."),
    L.T("Безопасный патч конфигурации Claude Desktop (claude_desktop_config.json): отключение телеметрии.")
   };
   patchScanBtn.Text=L.T("Проверить");
   patchBrowseBtn.Text=L.T("Обзор");
   patchPathTip.SetToolTip(patchBrowseBtn,L.T("Указать файл или папку вручную"));
   patchResetPathBtn.AccessibleName=L.T("Вернуть автопоиск");
   patchPathTip.SetToolTip(patchResetPathBtn,L.T("Вернуть автопоиск"));
   patchCopyPathBtn.AccessibleName=L.T("Копировать путь");
   patchPathTip.SetToolTip(patchCopyPathBtn,L.T("Копировать путь"));
   patchRuleCap.Text=L.T("ПРАВИЛО ПАТЧА");
   patchOutputCap.Text=L.T("ТЕХНИЧЕСКИЕ ПОДРОБНОСТИ");
   patchDryBtn.Text=L.T("Анализ");
   patchRestoreBtn.Text=L.T("Восстановить оригинал");
   if(patchScanned&&patchScanLang!=L.En&&!patchBusy){
    patchSummaries.Clear();patchScanned=false;
    if(nav.Selected==TabPatch&&(windowSession.Interactive||HasPatchScanTestOverride()))_=ScanPatchAsync();
   }
   RenderPatchTarget();
  }

  async Task ScanPatchAsync() {
   if(patchBusy||IsDisposed)return;
   patchBusyKind=PatchBusyKind.Scanning;RenderPatchTarget();
   var opts=BuildPatchScanOptions();
   try{
    patchCts?.Cancel();patchCts?.Dispose();
    patchCts=CancellationTokenSource.CreateLinkedTokenSource(lifeCts.Token);
    var results=await Task.Run(()=>PatchScanner.Scan(opts),patchCts.Token);
    if(IsDisposed)return;
    patchStatuses.Clear();
    foreach(var s in results)patchStatuses[s.TargetId]=s;
    patchScanned=true;patchScanLang=L.En;
    Log(L.T("Патч: сканирование завершено"));
   }catch(OperationCanceledException){}
   catch(Exception e){if(!IsDisposed){string errText=L.T("Ошибка сканирования: ")+e.Message;patchSummaries[patchTarget]=errText;patchOutput.Text=errText;Log("Patch scan: "+e.Message);}}
   finally{patchBusyKind=PatchBusyKind.None;if(!IsDisposed){RenderPatchTarget();UpdateScopeTiles();RefreshAppDetail();}}
  }

  async Task ScanPatchTargetAsync(PatchTargetId id) {
   if(patchBusy||IsDisposed)return;
   patchBusyKind=PatchBusyKind.Scanning;RenderPatchTarget();
   var opts=BuildPatchScanOptions();
   try{
    patchCts?.Cancel();patchCts?.Dispose();
    patchCts=CancellationTokenSource.CreateLinkedTokenSource(lifeCts.Token);
    var res=await Task.Run(()=>PatchScanner.ScanTarget(id,opts),patchCts.Token);
    if(IsDisposed)return;
    patchStatuses[id]=res;
    patchScanLang=L.En;
   }catch(OperationCanceledException){}
   catch(Exception e){if(!IsDisposed){patchSummaries[id]=L.T("Ошибка сканирования: ")+e.Message;Log("Patch scan: "+e.Message);}}
   finally{patchBusyKind=PatchBusyKind.None;if(!IsDisposed){RenderPatchTarget();}}
  }

  async Task DryRunPatchAsync() {
   var st=CurrentPatchStatus;var rule=SelectedPatchRule;
   if(patchBusy||st==null||!st.CanInspect||IsDisposed)return;
   patchBusyKind=PatchBusyKind.DryRun;RenderPatchTarget();
   var opts=BuildPatchExecutionOptions();
   try{
    patchCts?.Cancel();patchCts?.Dispose();
    patchCts=CancellationTokenSource.CreateLinkedTokenSource(lifeCts.Token);
    var plan=await Task.Run(()=>PatchExecutor.PreviewDryRun(st.TargetId,rule?.RuleId,opts),patchCts.Token);
    if(IsDisposed)return;
    var lines=new List<string>{
     L.T("Анализ (без записи на диск): ")+(plan.Success?(plan.IsAlreadyPatched?L.T("уже пропатчено"):L.T("готов к применению")):plan.ReasonCode),
     plan.TargetInUse?(L.En?"Status: File is locked by a running process — close the app before clicking Apply patch.":"Статус: Файл занят запущенной программой — закройте её перед нажатием «Применить патч»."):null,
     L.T("Путь: ")+(plan.TargetPath??"—")+(st.IsCustomPath?L.T(" (выбран вручную)"):L.T(" (автопоиск)")),
     L.T("Архитектура: ")+(plan.Architecture??"—")+" · "+L.T("Подпись: ")+SignatureLabel(plan.SignatureState),
     L.T("Правило: ")+(plan.RuleId??rule?.RuleId??"—")+(plan.SignatureMatched?L.T(" (сигнатура найдена)"):L.T(" (сигнатура не найдена)")),
     (L.En?"SHA-256 before: ":"SHA-256 до: ")+(plan.OriginalSha256??"—"),
     string.IsNullOrWhiteSpace(plan.PredictedSha256)||plan.PredictedSha256==plan.OriginalSha256?null:(L.En?"SHA-256 after: ":"SHA-256 после: ")+plan.PredictedSha256,
     L.T("Размер: ")+plan.OriginalSize+" -> "+plan.PredictedSize+" B",
     L.T("Участков замены: ")+(plan.Hunks.IsDefault?0:plan.Hunks.Length)+(plan.RequiresElevation?L.T(" · потребуется UAC"):"")+(plan.TargetInUse?L.T(" · файл занят процессом!"):"")
    };
    patchInUse[st.TargetId]=plan.TargetInUse;
    if(!plan.Hunks.IsDefaultOrEmpty){
     foreach(var h in plan.Hunks.Take(4)){
      lines.Add("  @0x"+h.Offset.ToString("X")+": "+h.OriginalPreview+" -> "+h.PatchedPreview);
     }
    }
    lines.Add(L.T("Хранилище AI DNS: ")+(plan.HasVaultBackup?L.T("есть"):L.T("нет"))+" · "+L.T("Внешняя копия: ")+ExternalBackupDescription(st));
    if(!plan.CacheDirectoriesToClear.IsDefaultOrEmpty)lines.Add(L.T("Очистка кэша Electron: ")+plan.CacheDirectoriesToClear.Length);
    if(st.SignatureState==PatchSignatureState.Valid&&!plan.IsAlreadyPatched)lines.Add(L.T("Внимание: изменение файла нарушит цифровую подпись Authenticode."));
    if(!plan.Success&&!string.IsNullOrWhiteSpace(plan.Message))lines.Add(L.T("Причина: ")+L.Swap(plan.Message,L.En));
    lines.Add(PatcherMessages.ServerLimitationNote);
    string sum=string.Join("\r\n",lines.Where(x=>!string.IsNullOrEmpty(x)));
    patchSummaries[st.TargetId]=sum;
    patchOutput.Text=sum;
    Log("Patch dry-run ("+st.TargetId+"): "+(plan.Success?"OK":plan.ReasonCode));
   }catch(OperationCanceledException){}
   catch(Exception e){if(!IsDisposed){patchSummaries[st.TargetId]=e.Message;patchOutput.Text=e.Message;Log("Patch dry-run: "+e.Message);}}
   finally{patchBusyKind=PatchBusyKind.None;if(!IsDisposed)RenderPatchTarget();}
  }

  async Task ApplyPatchAsync() {
   var st=CurrentPatchStatus;var rule=SelectedPatchRule;
   if(patchBusy||st==null||rule==null||!st.CanApply||!rule.Compatible||IsDisposed)return;
   if(!ConfirmPatchConsequences(st,rule,false))return;
   patchBusyKind=PatchBusyKind.Applying;RenderPatchTarget();
   var execOpts=BuildPatchExecutionOptions();
   var scanOpts=BuildPatchScanOptions();
   try{
    patchCts?.Cancel();patchCts?.Dispose();
    patchCts=CancellationTokenSource.CreateLinkedTokenSource(lifeCts.Token);
    var res=await PatchExecutor.ApplyAsync(st.TargetId,rule.RuleId,st.CurrentSha256,execOpts,patchCts.Token);
    if(IsDisposed)return;
    FormatPatchResult(res);
    var updated=await Task.Run(()=>PatchScanner.ScanTarget(st.TargetId,scanOpts),patchCts.Token);
    if(!IsDisposed&&updated!=null)patchStatuses[st.TargetId]=updated;
    Log("Patch apply ("+st.TargetId+"): "+(res.Success?"OK":res.ReasonCode));
   }catch(OperationCanceledException){}
   catch(Exception e){if(!IsDisposed){patchSummaries[st.TargetId]=e.Message;patchOutput.Text=e.Message;Log("Patch apply: "+e.Message);}}
   finally{patchBusyKind=PatchBusyKind.None;if(!IsDisposed){RenderPatchTarget();UpdateScopeTiles();RefreshAppDetail();}}
  }

  async Task RestorePatchAsync() {
   var st=CurrentPatchStatus;
   if(patchBusy||st==null||!st.CanRestore||IsDisposed)return;
   if(!ConfirmPatchConsequences(st,null,true))return;
   patchBusyKind=PatchBusyKind.Restoring;RenderPatchTarget();
   var execOpts=BuildPatchExecutionOptions();
   var scanOpts=BuildPatchScanOptions();
   try{
    patchCts?.Cancel();patchCts?.Dispose();
    patchCts=CancellationTokenSource.CreateLinkedTokenSource(lifeCts.Token);
    var res=await PatchExecutor.RestoreAsync(st.TargetId,execOpts,patchCts.Token);
    if(IsDisposed)return;
    FormatPatchResult(res);
    var updated=await Task.Run(()=>PatchScanner.ScanTarget(st.TargetId,scanOpts),patchCts.Token);
    if(!IsDisposed&&updated!=null)patchStatuses[st.TargetId]=updated;
    Log("Patch restore ("+st.TargetId+"): "+(res.Success?"OK":res.ReasonCode));
   }catch(OperationCanceledException){}
   catch(Exception e){if(!IsDisposed){patchSummaries[st.TargetId]=e.Message;patchOutput.Text=e.Message;Log("Patch restore: "+e.Message);}}
   finally{patchBusyKind=PatchBusyKind.None;if(!IsDisposed){RenderPatchTarget();UpdateScopeTiles();RefreshAppDetail();}}
  }

  void FormatPatchResult(PatchOperationResult res) {
   patchInUse[res.TargetId]=!res.Success&&res.ReasonCode==PatcherCodes.TargetInUse;
   var lines=new List<string>{
    (res.Success?L.T("Операция выполнена: "):L.T("Операция не выполнена: "))+PatcherMessages.StateLabel(res.ResultingState)+" ["+res.ReasonCode+"]",
    L.Swap(res.Message??"",L.En)
   };
   if(!res.Success&&res.ReasonCode==PatcherCodes.TargetInUse){
    string appName=PatchTargetCatalog.Get(res.TargetId).DisplayName;
    lines.Add(L.En?"How to fix: Close "+appName+" completely (including tray/background processes), then try again.":"Как исправить: полностью закройте "+appName+" (включая фон/трей) и повторите.");
   }
   if(!string.IsNullOrWhiteSpace(res.BeforeSha256)||!string.IsNullOrWhiteSpace(res.AfterSha256))
    lines.Add("SHA-256: "+ShortSha(res.BeforeSha256)+" -> "+ShortSha(res.AfterSha256));
   if(res.CacheCleared)lines.Add(L.T("Кэш кода Electron очищен."));
   if(res.Elevated)lines.Add(L.T("Выполнено с подтверждением прав администратора."));
   if(res.Success)lines.Add(L.T("Перезапустите приложение, чтобы изменения вступили в силу."));
   string sum=string.Join("\r\n",lines);
   patchSummaries[res.TargetId]=sum;
   patchOutput.Text=sum;
  }

#if TESTS
  internal static string CompactPatchPathForTest(string fullPath,Font font,int maxWidth)=>CompactPatchPath(fullPath,font,maxWidth);
#endif

  static string CompactPatchPath(string fullPath,Font font,int maxWidth) {
   if(string.IsNullOrEmpty(fullPath)||maxWidth<=0)return fullPath??"";
   const TextFormatFlags flags=TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding;
   if(TextRenderer.MeasureText(fullPath,font,Size.Empty,flags).Width<=maxWidth)return fullPath;
   int lastSep=fullPath.LastIndexOf('\\');
   if(lastSep<=3)return fullPath;
   string tail=fullPath.Substring(lastSep);
   string head=fullPath.Substring(0,Math.Min(3,lastSep));
   string[] parts=fullPath.Split('\\');
   if(parts.Length>=3){
    string candidate=head+"…"+tail;
    for(int i=parts.Length-2;i>=1;i--){
     string deeper=head+"…\\"+string.Join("\\",parts,i,parts.Length-i);
     if(TextRenderer.MeasureText(deeper,font,Size.Empty,flags).Width<=maxWidth)candidate=deeper;
     else break;
    }
    if(TextRenderer.MeasureText(candidate,font,Size.Empty,flags).Width<=maxWidth)return candidate;
   }
   return fullPath;
  }

  static string ShortSha(string sha)=>string.IsNullOrWhiteSpace(sha)?"—":sha.Length>16?sha.Substring(0,16)+"…":sha;
 }
}
