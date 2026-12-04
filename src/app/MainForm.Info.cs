using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AntigravityGeminiDns {
 public sealed partial class MainForm {
  LogoBox infoLogo;
  Label infoTitle,infoSubtitle,versionLabel,infoText,infoTech1,infoTech2,infoDescDetail;
  Panel infoDiv1,infoDiv2;
  Label updateStatusTitle,updateStatusSub;
  UpdateStatusIcon updateStatusIcon;
  LinkLabel updateInstallLink,updateOpenLink;
  PillButton updateCheckBtn;
  InfoLinkRow githubLinkRow,newsLinkRow;
  Label infoAuthorLabel;
  readonly ToolTip infoTip=Theme.CreateToolTip(6000);
  string infoLayoutKey;int infoLayoutNeed;
  UpdateCheckResult updateState=new UpdateCheckResult{State=UpdateState.NotChecked,CurrentVersion=AppInfo.Version};
  CancellationTokenSource updateCts;
  bool updateChecking,updateInstalling;
  string updateInstallStage="",updateInstallSub="";

  static string BuildPlatformLabel() {
   string arch=RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
   return L.T("Версия")+" "+AppInfo.Version+"  ·  Windows "+arch;
  }

  void BuildInfo(Panel pg) {
   infoLogo=new LogoBox{TabStop=false};pg.Controls.Add(infoLogo);
   infoTitle=MakeLabel("Claude DNS",Theme.Text,Theme.FontProduct(),Rectangle.Empty);infoTitle.UseMnemonic=false;pg.Controls.Add(infoTitle);
   infoSubtitle=MakeLabel("Claude Desktop & CLI DNS Bridge",Theme.Muted,Theme.FontBody(),Rectangle.Empty);infoSubtitle.UseMnemonic=false;pg.Controls.Add(infoSubtitle);
   versionLabel=MakeLabel(BuildPlatformLabel(),Theme.Muted,Theme.FontMeta(),Rectangle.Empty);versionLabel.UseMnemonic=false;pg.Controls.Add(versionLabel);

   infoText=MakeLabel(InfoTextFor(ScopeNow),Theme.Text,Theme.FontBody(),Rectangle.Empty);infoText.UseMnemonic=false;pg.Controls.Add(infoText);
   infoTech1=MakeLabel(L.T("Выборочные DNS-правила"),Theme.Muted,Theme.FontBody(),Rectangle.Empty);infoTech1.UseMnemonic=false;pg.Controls.Add(infoTech1);
   infoTech2=MakeLabel("DNS-over-HTTPS",Theme.Muted,Theme.FontBody(),Rectangle.Empty);infoTech2.UseMnemonic=false;pg.Controls.Add(infoTech2);
   infoDescDetail=MakeLabel(L.T("NRPT + DoH + Win10 Fallback"),Theme.Muted,Theme.FontBody(),Rectangle.Empty);infoDescDetail.UseMnemonic=false;pg.Controls.Add(infoDescDetail);

   infoDiv1=new Panel{BackColor=Theme.Divider};pg.Controls.Add(infoDiv1);

   updateStatusIcon=new UpdateStatusIcon{TabStop=false};pg.Controls.Add(updateStatusIcon);
   updateStatusTitle=MakeLabel("",Theme.Text,Theme.FontBody(true),Rectangle.Empty);updateStatusTitle.UseMnemonic=false;updateStatusTitle.AutoEllipsis=true;pg.Controls.Add(updateStatusTitle);
   updateStatusSub=MakeLabel("",Theme.Muted,Theme.FontMeta(),Rectangle.Empty);updateStatusSub.UseMnemonic=false;updateStatusSub.AutoEllipsis=true;pg.Controls.Add(updateStatusSub);
   updateInstallLink=new LinkLabel{
    Text=L.T("Установить обновление"),
    AutoSize=false,
    TextAlign=ContentAlignment.MiddleLeft,
    LinkColor=Theme.Green,
    ActiveLinkColor=Theme.Green,
    VisitedLinkColor=Theme.Green,
    LinkBehavior=LinkBehavior.HoverUnderline,
    BackColor=Color.Transparent,
    Font=Theme.F(8f,true),
    UseMnemonic=false,
    Visible=false
   };
   updateInstallLink.LinkClicked+=async(_,__)=>await InstallUpdateAsync();
   pg.Controls.Add(updateInstallLink);
   updateOpenLink=new LinkLabel{
    Text=L.T("Открыть релиз")+" ↗",
    AutoSize=false,
    TextAlign=ContentAlignment.MiddleLeft,
    LinkColor=Theme.AccentHover,
    ActiveLinkColor=Theme.Accent,
    VisitedLinkColor=Theme.AccentHover,
    LinkBehavior=LinkBehavior.HoverUnderline,
    BackColor=Color.Transparent,
    Font=Theme.F(8f,true),
    UseMnemonic=false,
    Visible=false
   };
   updateOpenLink.LinkClicked+=(_,__)=>OpenUrl(UpdateChecker.SafeReleaseUrl(updateState?.ReleaseUrl));
   pg.Controls.Add(updateOpenLink);

   updateCheckBtn=new PillButton{Icon=IconKind.Refresh,Text="",Fill=Theme.Raised,ForeColor=Theme.Text,AccessibleName=L.T("Проверить обновления")};
   updateCheckBtn.Click+=async(_,__)=>await CheckUpdatesManualAsync();
   infoTip.SetToolTip(updateCheckBtn,L.T("Проверить обновления"));
   pg.Controls.Add(updateCheckBtn);

   infoDiv2=new Panel{BackColor=Theme.Divider};pg.Controls.Add(infoDiv2);

   githubLinkRow=new InfoLinkRow{
    MarkKind=InfoLinkRow.Mark.GitHub,
    Text="GitHub",
    Subtitle=L.T("Исходный код и релизы")
   };
   githubLinkRow.Click+=(_,__)=>OpenUrl(UpdateChecker.RepoUrl);
   pg.Controls.Add(githubLinkRow);

   newsLinkRow=new InfoLinkRow{
    MarkKind=InfoLinkRow.Mark.Telegram,
    Text=L.T("Новости и проекты"),
    Subtitle="Telegram · Sexelysium"
   };
   newsLinkRow.Click+=(_,__)=>OpenUrl(UpdateChecker.TelegramNewsUrl);
   pg.Controls.Add(newsLinkRow);

   infoAuthorLabel=MakeLabel(L.T("Разработано ")+Credit,Theme.Muted,Theme.FontMeta(),Rectangle.Empty,ContentAlignment.MiddleCenter);
   infoAuthorLabel.UseMnemonic=false;
   pg.Controls.Add(infoAuthorLabel);
   pg.Disposed+=(_,__)=>infoTip.Dispose();

   updateState=UpdateChecker.FromCache(settings,AppInfo.Version);
   nav.UpdateAvailable=updateState.State==UpdateState.UpdateAvailable;
   RenderUpdateState();
   LayoutInfo();
  }

  void RelabelInfoPage() {
   if(infoTitle==null)return;
   versionLabel.Text=BuildPlatformLabel();
   infoText.Text=InfoTextFor(ScopeNow);
   infoTech1.Text=L.T("Выборочные DNS-правила");
   infoDescDetail.Text=L.T("Встроенный патчер");
   updateInstallLink.Text=L.T("Установить обновление");
   updateOpenLink.Text=L.T("Открыть релиз")+" ↗";
   updateCheckBtn.AccessibleName=L.T("Проверить обновления");
   infoTip.SetToolTip(updateCheckBtn,L.T("Проверить обновления"));
   githubLinkRow.Subtitle=L.T("Исходный код и релизы");
   newsLinkRow.Text=L.T("Новости и проекты");
   infoAuthorLabel.Text=L.T("Разработано ")+Credit;
   RenderUpdateState();
   infoLayoutKey=null;
   LayoutInfo();
  }

#if TESTS
  internal UpdateCheckResult UpdateStateForTest=>updateState;

  internal void SetUpdateStateForTest(UpdateCheckResult state) {
   updateState=state??new UpdateCheckResult{State=UpdateState.NotChecked,CurrentVersion=AppInfo.Version};
   if(updateState.State==UpdateState.UpToDate||updateState.State==UpdateState.UpdateAvailable||updateState.State==UpdateState.AheadOfRelease)lastConfirmedUpdate=updateState;
   updateChecking=updateState.State==UpdateState.Checking;
   updateInstalling=false;updateInstallStage="";updateInstallSub="";
   nav.UpdateAvailable=updateState.State==UpdateState.UpdateAvailable||(updateState.State==UpdateState.Error&&lastConfirmedUpdate?.State==UpdateState.UpdateAvailable);
   RenderUpdateState();
   if(IsHandleCreated)FitServiceViewport();else LayoutInfo();
  }
#endif

  async Task CheckUpdatesOnLaunchAsync() {
   if(!windowSession.Interactive||!UpdateChecker.ShouldAutoCheck(settings,DateTime.UtcNow))return;
   await RunUpdateCheckAsync();
  }

  async Task CheckUpdatesManualAsync() {
   if(updateChecking||updateInstalling)return;
   await RunUpdateCheckAsync();
  }

  UpdateCheckResult lastConfirmedUpdate;
  async Task RunUpdateCheckAsync() {
   if(updateChecking||updateInstalling||IsDisposed||Disposing)return;
   if(lastConfirmedUpdate==null){var cached=UpdateChecker.FromCache(settings,AppInfo.Version);if(cached.State==UpdateState.UpToDate||cached.State==UpdateState.UpdateAvailable||cached.State==UpdateState.AheadOfRelease)lastConfirmedUpdate=cached;}
   updateChecking=true;
   updateState=new UpdateCheckResult{State=UpdateState.Checking,CurrentVersion=AppInfo.Version};
   RenderUpdateState();
   updateCts?.Cancel();updateCts?.Dispose();
   updateCts=new CancellationTokenSource();
   var token=updateCts.Token;
   try {
    var result=await UpdateChecker.CheckAsync(AppInfo.Version,token);
    if(IsDisposed||Disposing||token.IsCancellationRequested)return;
    if(result.State==UpdateState.UpToDate||result.State==UpdateState.UpdateAvailable||result.State==UpdateState.AheadOfRelease){
     lastConfirmedUpdate=result;
     settings.LastUpdateCheckUtc=(result.CheckedUtc??DateTime.UtcNow).ToString("o");
     settings.LastUpdateLatestVersion=result.LatestVersion??"";
     settings.LastUpdateReleaseUrl=result.ReleaseUrl??"";
     SaveSettings();
    }
    updateState=result;
    nav.UpdateAvailable=result.State==UpdateState.UpdateAvailable||(result.State==UpdateState.Error&&lastConfirmedUpdate?.State==UpdateState.UpdateAvailable);
   }catch(OperationCanceledException){
   }catch{
    if(!IsDisposed&&!Disposing){
     updateState=new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=AppInfo.Version,ErrorCode="UNKNOWN"};
     nav.UpdateAvailable=lastConfirmedUpdate?.State==UpdateState.UpdateAvailable;
    }
   }finally{
    updateChecking=false;
    if(!IsDisposed&&!Disposing){
     RenderUpdateState();
     if(IsHandleCreated)FitServiceViewport();else LayoutInfo();
    }
   }
  }

  bool UpdateRestartBlocked=>busy||benchRunning||PatchWriteBusy||recoveryNeeded;

  async Task InstallUpdateAsync() {
   if(updateInstalling||updateChecking||IsDisposed||Disposing)return;
   var targetRelease=updateState;
   if(targetRelease==null||!targetRelease.CanSelfUpdate)return;
   if(UpdateRestartBlocked){
    Tell(L.T("Обновление недоступно во время активной операции или при необходимости восстановления."));
    return;
   }
   string currentExe=Environment.ProcessPath;
   if(!UpdateChecker.CanReplaceInPlace(currentExe,out _)){
    Tell(L.T("Папка программы защищена от записи. Скачайте релиз вручную с GitHub Releases."));
    OpenUrl(UpdateChecker.SafeReleaseUrl(targetRelease.ReleaseUrl));
    return;
   }
   string prompt=L.T("Установить версию ")+targetRelease.LatestVersion+L.T("? Приложение скачает релиз по HTTPS, проверит SHA-256 и перезапустится. Ваши настройки и состояние DNS-моста сохранятся.");
   if(MessageBox.Show(this,prompt,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;

   updateInstalling=true;
   updateInstallStage=L.T("Скачивание обновления…");
   updateInstallSub=targetRelease.LatestVersion;
   RenderUpdateState();
   if(IsHandleCreated)FitServiceViewport();else LayoutInfo();

   updateCts?.Cancel();updateCts?.Dispose();
   updateCts=new CancellationTokenSource();
   var token=updateCts.Token;
   UpdateStageResult staged=null;
   bool helperStarted=false;
   try {
    var progress=new Progress<UpdateProgress>(p=>{
     if(IsDisposed||Disposing||!updateInstalling)return;
     if(p.Stage=="verify"||p.Stage=="checksum"){
      updateInstallStage=L.T("Проверка SHA-256…");
      updateInstallSub=targetRelease.AssetName;
     }else if(p.Stage=="download"){
      updateInstallStage=L.T("Скачивание обновления…");
      updateInstallSub=p.Percent>=0?targetRelease.LatestVersion+" · "+p.Percent+"%":targetRelease.LatestVersion;
     }
     RenderUpdateState();
    });
    staged=await UpdateChecker.DownloadAndStageAsync(targetRelease,progress,token);
    if(IsDisposed||Disposing||token.IsCancellationRequested)return;
    if(!staged.Ok){
     updateInstalling=false;updateInstallStage="";updateInstallSub="";
     updateState=new UpdateCheckResult{
      State=UpdateState.Error,
      CurrentVersion=AppInfo.Version,
      LatestVersion=targetRelease.LatestVersion,
      ReleaseUrl=targetRelease.ReleaseUrl,
      ErrorCode=staged.ErrorCode
     };
     RenderUpdateState();
     if(IsHandleCreated)FitServiceViewport();else LayoutInfo();
     return;
    }
    // A DNS or patch operation can start while the download is awaiting I/O.
    if(UpdateRestartBlocked){
     updateInstalling=false;updateInstallStage="";updateInstallSub="";
     RenderUpdateState();
     if(IsHandleCreated)FitServiceViewport();else LayoutInfo();
     Tell(L.T("Обновление недоступно во время активной операции или при необходимости восстановления."));
     return;
    }
    updateInstallStage=L.T("Запуск обновления…");
    updateInstallSub=targetRelease.LatestVersion;
    RenderUpdateState();
    SaveSettings();
    if(!UpdateChecker.TryLaunchApplyUpdate(staged,currentExe,minimized:false,out string launchErr)){
     updateInstalling=false;updateInstallStage="";updateInstallSub="";
     updateState=new UpdateCheckResult{
      State=UpdateState.Error,
      CurrentVersion=AppInfo.Version,
      LatestVersion=targetRelease.LatestVersion,
      ReleaseUrl=targetRelease.ReleaseUrl,
      ErrorCode=string.IsNullOrEmpty(launchErr)?"UPDATE_STAGE_FAILED":launchErr
     };
     RenderUpdateState();
     if(IsHandleCreated)FitServiceViewport();else LayoutInfo();
     return;
    }
    // Clean exit so the staged updater can atomically replace the EXE and relaunch.
    // DNS bridge rules/state.json and settings.json remain completely intact.
    helperStarted=true;
    exiting=true;
    CrashGuard.MarkClean();
    Application.Exit();
   }catch(OperationCanceledException){
    updateInstalling=false;updateInstallStage="";updateInstallSub="";
    if(!IsDisposed&&!Disposing){RenderUpdateState();if(IsHandleCreated)FitServiceViewport();else LayoutInfo();}
   }catch{
    updateInstalling=false;updateInstallStage="";updateInstallSub="";
    if(!IsDisposed&&!Disposing){
     updateState=new UpdateCheckResult{State=UpdateState.Error,CurrentVersion=AppInfo.Version,LatestVersion=targetRelease.LatestVersion,ReleaseUrl=targetRelease.ReleaseUrl,ErrorCode="UPDATE_STAGE_FAILED"};
     RenderUpdateState();
     if(IsHandleCreated)FitServiceViewport();else LayoutInfo();
    }
   }finally{
    if(!helperStarted&&staged?.Ok==true)UpdateChecker.SchedulePostUpdateCleanup(staged.StageDir);
   }
  }

  static bool IsInstallUpdateError(string code)=>code switch{
   "CHECKSUM_MISMATCH" or "CHECKSUM_MISSING" or "CHECKSUM_DOWNLOAD_FAILED" or "CHECKSUM_TOO_LARGE" or
   "ARCHIVE_INVALID" or "ARCHIVE_MISSING_EXE" or "INVALID_EXECUTABLE" or "UNSUPPORTED_ARCH" or
   "VERSION_PROBE_MISMATCH" or "VERSION_PROBE_FAILED" or "DOWNLOAD_TRUNCATED" or
   "UNSAFE_REDIRECT" or "TOO_MANY_REDIRECTS" or "UPDATE_STAGE_FAILED" or "HELPER_START_FAILED" or
   "ASSET_UNAVAILABLE" or "PACKAGE_TOO_LARGE" or "TARGET_NOT_WRITABLE" or "REPARSE_REJECTED"=>true,
   _=>false
  };

  void ShowUpdateNotice() {
   string err=UpdateChecker.ConsumeLastUpdateError();
   if(string.IsNullOrWhiteSpace(err))return;
   Log("Update failed and rolled back: "+err);
   Tell(L.T("Предыдущее обновление не удалось и было отменено: ")+err);
  }

  void RenderUpdateState() {
   if(updateStatusTitle==null)return;
   var st=updateState??new UpdateCheckResult{State=UpdateState.NotChecked,CurrentVersion=AppInfo.Version};
   updateStatusIcon.State=updateInstalling?UpdateState.Checking:st.State;
   updateCheckBtn.Enabled=!updateChecking&&!updateInstalling;
   bool isInstallErr=st.State==UpdateState.Error&&IsInstallUpdateError(st.ErrorCode);
   bool showRelease=!updateInstalling&&(st.State==UpdateState.UpdateAvailable||(isInstallErr&&!string.IsNullOrWhiteSpace(st.ReleaseUrl)));
   bool showInstall=!updateInstalling&&st.State==UpdateState.UpdateAvailable&&st.CanSelfUpdate;
   updateInstallLink.Visible=showInstall;
   updateOpenLink.Visible=showRelease;
   if(updateInstalling){
    updateStatusTitle.Text=string.IsNullOrEmpty(updateInstallStage)?L.T("Скачивание обновления…"):updateInstallStage;
    updateStatusSub.Text=updateInstallSub;
    return;
   }
   switch(st.State){
    case UpdateState.Checking:
     updateStatusTitle.Text=L.T("Проверка обновлений…");
     updateStatusSub.Text=L.T("Запрос к GitHub Releases");
     break;
    case UpdateState.UpToDate:
     updateStatusTitle.Text=L.T("Установлена актуальная версия");
     updateStatusSub.Text=L.T("Версия")+" "+(string.IsNullOrEmpty(st.CurrentVersion)?AppInfo.Version:st.CurrentVersion);
     break;
    case UpdateState.UpdateAvailable:
     updateStatusTitle.Text=L.T("Доступна новая версия");
     updateStatusSub.Text=(string.IsNullOrEmpty(st.CurrentVersion)?AppInfo.Version:st.CurrentVersion)+" → "+st.LatestVersion;
     break;
    case UpdateState.AheadOfRelease:
     updateStatusTitle.Text=L.T("Установлена более новая сборка");
     updateStatusSub.Text=(string.IsNullOrEmpty(st.CurrentVersion)?AppInfo.Version:st.CurrentVersion)+" ("+L.T("релиз")+" "+st.LatestVersion+")";
     break;
    case UpdateState.Error:
     updateStatusTitle.Text=isInstallErr?L.T("Не удалось установить обновление"):L.T("Не удалось проверить обновления");
     updateStatusSub.Text=st.ErrorCode switch{
      "NO_RELEASE"=>L.T("Стабильные релизы не найдены"),
      "NO_STABLE_RELEASE"=>L.T("Стабильный релиз не опубликован"),
      "RATE_LIMIT"=>L.T("Превышен лимит запросов GitHub"),
      "TIMEOUT"=>L.T("Превышено время ожидания"),
      "NETWORK"=>L.T("Нет ответа от GitHub"),
      "CHECKSUM_MISMATCH"=>L.T("Контрольная сумма SHA-256 не совпала"),
      "CHECKSUM_MISSING"=>L.T("Не найдена контрольная сумма SHA-256"),
      "ARCHIVE_INVALID" or "ARCHIVE_MISSING_EXE" or "INVALID_EXECUTABLE" or "UNSUPPORTED_ARCH" or "VERSION_PROBE_MISMATCH" or "VERSION_PROBE_FAILED"=>L.T("Повреждённый архив или исполняемый файл"),
      "DOWNLOAD_TRUNCATED"=>L.T("Загрузка прервана"),
      "UNSAFE_REDIRECT" or "TOO_MANY_REDIRECTS"=>L.T("Небезопасное перенаправление при загрузке"),
      "UPDATE_STAGE_FAILED" or "HELPER_START_FAILED" or "ASSET_UNAVAILABLE" or "PACKAGE_TOO_LARGE" or "CHECKSUM_DOWNLOAD_FAILED"=>L.T("Не удалось подготовить обновление"),
      _=>L.T("Ошибка ответа GitHub")
     };
     break;
    default:
     updateStatusTitle.Text=L.T("Проверка ещё не выполнялась");
     updateStatusSub.Text=L.T("Нажмите, чтобы проверить на GitHub");
     break;
   }
  }

  int LayoutInfo() {
   if(infoTitle==null)return 0;
   var page=pages[TabInfo];
   float s=LayoutScale;int R(float v)=>(int)Math.Round(v*s);
   int pad=R(20),availW=page.ClientSize.Width>0?page.ClientSize.Width:R(W),iw=Math.Max(1,availW-2*pad);
   int logoSz=R(46),tx=pad+logoSz+R(14),tw=Math.Max(1,pad+iw-tx);
   bool showRelease=!updateInstalling&&(updateState.State==UpdateState.UpdateAvailable||(updateState.State==UpdateState.Error&&IsInstallUpdateError(updateState.ErrorCode)&&!string.IsNullOrWhiteSpace(updateState.ReleaseUrl)));
   bool showInstall=!updateInstalling&&updateState.State==UpdateState.UpdateAvailable&&updateState.CanSelfUpdate;
   string key=availW+"|"+page.ClientSize.Height+"|"+s+"|"+versionLabel.Text+"|"+infoText.Text+"|"+infoTech1.Text+"|"+infoDescDetail.Text+"|"+updateStatusTitle.Text+"|"+updateStatusSub.Text+"|"+showRelease+"|"+showInstall+"|"+githubLinkRow.Subtitle+"|"+newsLinkRow.Text+"|"+infoAuthorLabel.Text;
   if(key==infoLayoutKey)return infoLayoutNeed;

   int Fit(Label l,int width)=>Math.Max(l.Font.Height,l.GetPreferredSize(new Size(Math.Max(1,width),0)).Height);
   int hTitle=Fit(infoTitle,tw),hSub=Fit(infoSubtitle,tw),hVer=Fit(versionLabel,tw);
   int idTextH=hTitle+hSub+hVer+R(2);
   int blockA=Math.Max(logoSz,idTextH);
   int hDesc1=Fit(infoText,iw),hTech1=Fit(infoTech1,iw),hTech2=Fit(infoTech2,iw),hDesc2=Fit(infoDescDetail,iw);
   int btnSz=R(28),iconSz=R(20),textLeft=pad+iconSz+R(10),textW=Math.Max(1,pad+iw-btnSz-R(8)-textLeft);
   int hUpdTitle=Fit(updateStatusTitle,textW),hUpdSub=Fit(updateStatusSub,textW);
   int linkGap=R(10);
   int wInstall=showInstall?Math.Min(textW,updateInstallLink.GetPreferredSize(Size.Empty).Width+R(2)):0;
   int wOpen=showRelease?Math.Min(textW,updateOpenLink.GetPreferredSize(Size.Empty).Width+R(2)):0;
   bool linksInline=showInstall&&showRelease&&(wInstall+linkGap+wOpen<=textW);
   int hInstall=showInstall?Fit(updateInstallLink,linksInline?wInstall:textW):0;
   int hOpen=showRelease?Fit(updateOpenLink,linksInline?wOpen:textW):0;
   int hUpdLink=!showRelease?0:(linksInline?Math.Max(hInstall,hOpen)+R(2):(showInstall?hInstall+R(2)+hOpen+R(2):hOpen+R(2)));
   int updRowH=Math.Max(R(36),hUpdTitle+hUpdSub+R(2)+hUpdLink);
   int linkRowH=R(40);
   int hAuthor=Fit(infoAuthorLabel,iw);

   int scroll=page.AutoScrollPosition.Y;
   int y=R(10)+scroll;
   infoLogo.SetBounds(pad,y+(blockA-logoSz)/2,logoSz,logoSz);
   int ty=y+(blockA-idTextH)/2;
   infoTitle.SetBounds(tx,ty,tw,hTitle);
   infoSubtitle.SetBounds(tx,ty+hTitle+R(1),tw,hSub);
   versionLabel.SetBounds(tx,ty+hTitle+hSub+R(1),tw,hVer);
   y+=blockA+R(12);

   infoText.SetBounds(pad,y,iw,hDesc1);
   y+=hDesc1+R(8);
   int techGap=R(2);
   infoTech1.SetBounds(pad,y,iw,hTech1);y+=hTech1+techGap;
   infoTech2.SetBounds(pad,y,iw,hTech2);y+=hTech2+techGap;
   infoDescDetail.SetBounds(pad,y,iw,hDesc2);
   y+=hDesc2+R(12);

   infoDiv1.SetBounds(pad,y,iw,1);
   y+=1+R(10);

   updateStatusIcon.SetBounds(pad,y+(hUpdTitle+hUpdSub+R(2)-iconSz)/2,iconSz,iconSz);
   updateStatusTitle.SetBounds(textLeft,y,textW,hUpdTitle);
   updateStatusSub.SetBounds(textLeft,y+hUpdTitle+R(1),textW,hUpdSub);
   int linkY=y+hUpdTitle+hUpdSub+R(3);
   if(showInstall&&showRelease){
    if(linksInline){
     updateInstallLink.SetBounds(textLeft,linkY,wInstall,hInstall);
     updateOpenLink.SetBounds(textLeft+wInstall+linkGap,linkY,wOpen,hOpen);
    }else{
     updateInstallLink.SetBounds(textLeft,linkY,textW,hInstall);
     updateOpenLink.SetBounds(textLeft,linkY+hInstall+R(2),textW,hOpen);
    }
   }else if(showRelease){
    updateInstallLink.SetBounds(textLeft,y,1,1);
    updateOpenLink.SetBounds(textLeft,linkY,textW,hOpen);
   }else{
    updateInstallLink.SetBounds(textLeft,y,1,1);
    updateOpenLink.SetBounds(textLeft,y,1,1);
   }
   updateCheckBtn.SetBounds(pad+iw-btnSz,y+(hUpdTitle+hUpdSub+R(2)-btnSz)/2,btnSz,btnSz);
   y+=updRowH+R(10);

   infoDiv2.SetBounds(pad,y,iw,1);
   y+=1+R(10);

   githubLinkRow.SetBounds(pad,y,iw,linkRowH);
   y+=linkRowH+R(4);
   newsLinkRow.SetBounds(pad,y,iw,linkRowH);
   y+=linkRowH;

   int minAuthorY=y+R(10);
   int bottomAuthorY=page.ClientSize.Height-hAuthor-R(12)+scroll;
   int authorY=Math.Max(minAuthorY,bottomAuthorY);
   infoAuthorLabel.SetBounds(pad,authorY,iw,hAuthor);

   infoLayoutKey=key;
   infoLayoutNeed=authorY-scroll+hAuthor+R(12);
   page.AutoScrollMinSize=infoLayoutNeed>page.ClientSize.Height?new Size(0,infoLayoutNeed):Size.Empty;
   return infoLayoutNeed;
  }

  static void OpenUrl(string url){
   if(string.IsNullOrWhiteSpace(url)||!Uri.TryCreate(url.Trim(),UriKind.Absolute,out var uri)||uri.Scheme!=Uri.UriSchemeHttps)return;
   try{Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});}catch{}
  }

  sealed class UpdateStatusIcon:Surface {
   UpdateState state=UpdateState.NotChecked;
   [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public UpdateState State{get=>state;set{if(state!=value){state=value;Invalidate();}}}
   protected override void OnPaint(PaintEventArgs e) {
    var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
    float k=K,sz=Math.Min(Width,Height),pad=1.5f*k;
    var r=new RectangleF((Width-sz)/2f+pad,(Height-sz)/2f+pad,sz-2*pad,sz-2*pad);
    Color ink=state switch{
     UpdateState.UpToDate=>Theme.Green,
     UpdateState.UpdateAvailable=>Theme.AccentHover,
     UpdateState.Checking=>Theme.AccentHover,
     UpdateState.AheadOfRelease=>Theme.Muted,
     UpdateState.Error=>Theme.Amber,
     _=>Theme.Muted
    };
    using var pen=new Pen(ink,1.5f*k){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
    g.DrawEllipse(pen,r);
    float cx=r.X+r.Width/2f,cy=r.Y+r.Height/2f,u=r.Width/16f;
    switch(state){
     case UpdateState.UpToDate:
      g.DrawLines(pen,new[]{new PointF(cx-3.2f*u,cy+.2f*u),new PointF(cx-.8f*u,cy+2.8f*u),new PointF(cx+3.6f*u,cy-2.4f*u)});
      break;
     case UpdateState.UpdateAvailable:
      g.DrawLine(pen,cx,cy-3.5f*u,cx,cy+3.2f*u);
      g.DrawLines(pen,new[]{new PointF(cx-2.8f*u,cy+.6f*u),new PointF(cx,cy+3.5f*u),new PointF(cx+2.8f*u,cy+.6f*u)});
      break;
     case UpdateState.Error:
      g.DrawLine(pen,cx,cy-3.4f*u,cx,cy+1.1f*u);
      using(var b=new SolidBrush(ink))g.FillEllipse(b,cx-.9f*u,cy+2.6f*u,1.8f*u,1.8f*u);
      break;
     case UpdateState.Checking:
      g.DrawArc(pen,new RectangleF(cx-3.8f*u,cy-3.8f*u,7.6f*u,7.6f*u),-45f,250f);
      break;
     default:
      using(var b=new SolidBrush(ink))g.FillEllipse(b,cx-.9f*u,cy-3.6f*u,1.8f*u,1.8f*u);
      g.DrawLine(pen,cx,cy-.8f*u,cx,cy+3.5f*u);
      break;
    }
   }
  }

  internal sealed class InfoLinkRow:Surface {
   public enum Mark{GitHub,Telegram}
   public Mark MarkKind=Mark.GitHub;
   string sub="";
   readonly Anim hoverA;
   [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]public string Subtitle{get=>sub;set{if(sub!=value){sub=value;Invalidate();}}}
   public InfoLinkRow(){AccessibleRole=AccessibleRole.Link;Cursor=Cursors.Hand;Font=Theme.FontBody(true);Height=42;hoverA=new Anim(this,0f,Theme.HoverMs);}
   protected override void OnMouseEnter(EventArgs e){hoverA.To(1f);base.OnMouseEnter(e);}
   protected override void OnMouseLeave(EventArgs e){hoverA.To(0f);base.OnMouseLeave(e);}
   protected override void OnTextChanged(EventArgs e){AccessibleName=Text;Invalidate();base.OnTextChanged(e);}
   protected override bool IsInputKey(Keys k)=>k==Keys.Space||k==Keys.Enter||base.IsInputKey(k);
   protected override void OnKeyUp(KeyEventArgs e){if(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter)OnClick(EventArgs.Empty);base.OnKeyUp(e);}
   protected override void OnPaint(PaintEventArgs e) {
    var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;float k=K;
    if(hoverA.Value>0)using(var p=Theme.Round(new RectangleF(-4*k,2*k,Width+8*k-1,Height-4*k),Theme.RadiusMd*k))using(var b=new SolidBrush(Color.FromArgb((int)(180*hoverA.Value),Theme.RowHover)))g.FillPath(b,p);
    float iconSz=18*k,iy=(Height-iconSz)/2f;
    Color iconInk=Theme.Mix(Theme.Muted,Theme.AccentHover,0.35f+0.65f*hoverA.Value);
    if(MarkKind==Mark.Telegram)DrawTelegramOutline(g,new RectangleF(2*k,iy,iconSz,iconSz),iconInk,k);
    else DrawGitHubMark(g,new RectangleF(2*k,iy,iconSz,iconSz),iconInk,k);
    int left=(int)Math.Round(iconSz+12*k);
    RowKit.Texts(g,Text,sub,Font,new Rectangle(left,0,Math.Max(1,(int)(Width-left-22*k)),Height),Theme.Text,Theme.Muted,k);
    Color arrInk=Theme.Mix(Theme.Muted,Theme.Text,hoverA.Value);
    using(var ap=new Pen(arrInk,1.4f*k){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}){
     float ax=Width-11*k,ay=Height/2f-3*k,aw=6*k;
     g.DrawLine(ap,ax,ay+aw,ax+aw,ay);
     g.DrawLines(ap,new[]{new PointF(ax+1.5f*k,ay),new PointF(ax+aw,ay),new PointF(ax+aw,ay+4.5f*k)});
    }
    if(ShowFocusCues)Theme.FocusRing(g,this,Theme.RadiusMd);
   }
   static void DrawGitHubMark(Graphics g,RectangleF r,Color ink,float k) {
    float s=r.Width/16f;
    var sv=g.Save();g.TranslateTransform(r.X,r.Y);g.ScaleTransform(s,s);
    using var p=new GraphicsPath();
    // Clean octocat silhouette in 16x16 space
    p.AddArc(1.2f,1.2f,13.6f,13.6f,112f,316f);
    using var pen=new Pen(ink,1.4f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
    g.DrawPath(pen,p);
    g.DrawBezier(pen,5.8f,14.2f,5.8f,12.2f,5.8f,11.6f,6.4f,11.0f);
    g.DrawBezier(pen,10.2f,14.2f,10.2f,12.2f,10.2f,11.6f,9.6f,11.0f);
    g.DrawBezier(pen,6.4f,11.0f,4.2f,10.6f,3.6f,9.2f,3.6f,7.2f);
    g.DrawBezier(pen,3.6f,7.2f,3.6f,6.2f,4.0f,5.4f,4.6f,4.8f);
    g.DrawLine(pen,4.6f,4.8f,4.9f,3.5f);
    g.DrawLine(pen,4.9f,3.5f,6.2f,4.2f);
    g.DrawLine(pen,6.2f,4.2f,9.8f,4.2f);
    g.DrawLine(pen,9.8f,4.2f,11.1f,3.5f);
    g.DrawLine(pen,11.1f,3.5f,11.4f,4.8f);
    g.DrawBezier(pen,11.4f,4.8f,12.0f,5.4f,12.4f,6.2f,12.4f,7.2f);
    g.DrawBezier(pen,12.4f,7.2f,12.4f,9.2f,11.8f,10.6f,9.6f,11.0f);
    g.Restore(sv);
   }
   static void DrawTelegramOutline(Graphics g,RectangleF r,Color ink,float k) {
    float s=r.Width/16f;
    var sv=g.Save();g.TranslateTransform(r.X,r.Y);g.ScaleTransform(s,s);
    using var pen=new Pen(ink,1.4f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
    g.DrawPolygon(pen,new[]{new PointF(1.8f,7.8f),new PointF(14.2f,2.6f),new PointF(12.0f,13.4f),new PointF(7.6f,9.8f)});
    g.DrawLine(pen,14.2f,2.6f,6.2f,8.8f);
    g.DrawLine(pen,6.2f,8.8f,6.5f,12.2f);
    g.DrawLine(pen,6.5f,12.2f,8.2f,10.3f);
    g.Restore(sv);
   }
  }
 }
}
