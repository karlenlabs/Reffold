#ifndef Payload
  #error Payload must point to the verified Reffold.exe
#endif
#define Version GetFileProductVersionString(Payload)
#ifdef TestRoot
  #define ProductId "Reffold.Test." + TestId
  #define Location TestRoot + "\Programs\Reffold"
  #define MenuLink TestRoot + "\Start Menu\Reffold"
  #define DesktopLink TestRoot + "\Desktop\Reffold"
  #define RunKey "Software\ReffoldTests\" + TestId
#else
  #define ProductId "Reffold.Desktop"
  #define Location "{localappdata}\Programs\Reffold"
  #define MenuLink "{userprograms}\Reffold"
  #define DesktopLink "{userdesktop}\Reffold"
  #define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"
#endif

[Setup]
AppId={#ProductId}
AppName=Reffold
AppVersion={#Version}
AppVerName=Reffold {#Version}
VersionInfoVersion={#Version}
VersionInfoProductName=Reffold
VersionInfoDescription=Установка Reffold
DefaultDirName={#Location}
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
DisableReadyPage=yes
DisableFinishedPage=no
DisableStartupPrompt=yes
PrivilegesRequired=lowest
SetupArchitecture=x64
MinVersion=10.0.19041
UninstallDisplayName=Reffold
UninstallDisplayIcon={app}\Reffold.exe
SetupIconFile=..\src\ReferencePocket\Icons\Reffold.ico
WizardStyle=modern dark windows11 hidebevels
WizardBackColor=#1C1B26
WizardImageBackColor=#1C1B26
WizardImageFile={#Panel}
WizardSmallImageFile=..\prototypes\reffold-pocket\png\3A-classic.png
WizardSizePercent=118,112
SetupMutex=Local\{#ProductId}.Setup
CloseApplications=no
RestartApplications=no
Compression=lzma2/normal
SolidCompression=yes
OutputBaseFilename=Reffold-Setup-{#Version}-x64

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Messages]
SetupWindowTitle=Установка Reffold
ButtonNext=Установить
ButtonInstall=Установить
ButtonFinish=Готово
WizardInstalling=Установка Reffold
InstallingLabel=Копируем приложение и создаём ярлыки.
WelcomeLabel1=Reffold
ClickNext=
WelcomeLabel2=Сохраняйте референсы с панели задач.%nНаходите их по тексту, цвету или тегам.
FinishedHeadingLabel=Reffold готов
FinishedLabel=Сделайте скриншот, наведите курсор на карман и нажмите Ctrl+V.%n%nНажмите на карман, чтобы открыть галерею.
ClickFinish=
UninstallAppFullTitle=Удаление Reffold
ConfirmUninstall=Удалить Reffold и его ярлыки?%n%nКоллекция, корзина и настройки останутся на компьютере.
UninstalledAll=Reffold удалён. Ваша коллекция и настройки сохранены.

[Files]
Source: "{#Payload}"; DestDir: "{app}"; DestName: "Reffold.exe"; Flags: ignoreversion

[Icons]
Name: "{#MenuLink}"; Filename: "{app}\Reffold.exe"; WorkingDir: "{app}"; Check: MenuAvailable; AfterInstall: MenuCreated; Flags: uninsneveruninstall
Name: "{#DesktopLink}"; Filename: "{app}\Reffold.exe"; WorkingDir: "{app}"; Check: AddDesktop; AfterInstall: DesktopCreated; Flags: uninsneveruninstall

[Run]
#ifdef TestRoot
Filename: "{app}\Reffold.exe"; Description: "Запустить Reffold"; Flags: nowait postinstall skipifsilent unchecked
#else
Filename: "{app}\Reffold.exe"; Description: "Запустить Reffold"; Flags: nowait postinstall skipifsilent
#endif

[Code]
const
  RemoveKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#ProductId}_is1';
  StartupKey = '{#RunKey}';
  Busy = 'Закройте Reffold через правый клик по карману → «Выход» и повторите попытку.';
var
  Desktop: TNewCheckBox;
  Updating, WroteMenu, WroteDesktop, Committed: Boolean;

function OwnedInstall: Boolean;
var
  Path: String;
begin
  Result := RegQueryStringValue(HKCU, RemoveKey, 'InstallLocation', Path) and
    (CompareText(RemoveBackslashUnlessRoot(Path), ExpandConstant('{#Location}')) = 0);
end;

function Available(const Path: String): Boolean;
var
  Stream: TFileStream;
begin
  Result := True;
  if not FileExists(Path) then exit;
  try
    Stream := TFileStream.Create(Path, fmOpenReadWrite or fmShareDenyNone);
    Stream.Free;
  except
    Result := False;
  end;
end;

procedure MenuCreated;
begin
  WroteMenu := True;
end;

procedure DesktopCreated;
begin
  WroteDesktop := True;
end;

procedure CurStepChanged(Step: TSetupStep);
begin
  if Step = ssPostInstall then Committed := True;
end;

function MenuAvailable: Boolean;
begin
  Result := not FileExists(ExpandConstant('{#MenuLink}.lnk'));
end;

function AddDesktop: Boolean;
begin
  Result := Desktop.Checked and not FileExists(ExpandConstant('{#DesktopLink}.lnk'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Path: String;
  Existing: Int64;
begin
  Result := '';
  Path := ExpandConstant('{app}\Reffold.exe');
  if CompareText(ExpandConstant('{app}'), ExpandConstant('{#Location}')) <> 0 then
    Result := 'Установка доступна только в папку Reffold текущего пользователя.'
  else if (FileExists(Path) or RegKeyExists(HKCU, RemoveKey)) and not OwnedInstall then
    Result := 'Не удалось подтвердить предыдущую установку. Проверьте папку ' + ExpandConstant('{app}')
  else if not Available(Path) then
    Result := Busy
  else if FileExists(Path) and GetPackedVersion(Path, Existing) and
          (ComparePackedVersion(Existing, PackVersionComponents({#StringChange(GetVersionNumbersString(Payload), ".", ",")})) > 0) then
    Result := 'Уже установлена более новая версия Reffold.';
end;

procedure InitializeWizard;
var
  Hint: TNewStaticText;
  X, W, H: Integer;
begin
  Updating := OwnedInstall;
  X := WizardForm.WelcomeLabel1.Left + ScaleX(17);
  W := WizardForm.WelcomeLabel1.Width - ScaleX(30);
  H := WizardForm.WelcomePage.ClientHeight;
  WizardForm.WelcomeLabel1.Font.Size := 24;
  WizardForm.FinishedHeadingLabel.Font.Size := 21;
  WizardForm.WelcomeLabel1.SetBounds(X, H div 8, W, ScaleY(48));
  WizardForm.WelcomeLabel2.Font.Size := 11;
  WizardForm.WelcomeLabel2.SetBounds(X, H div 8 + ScaleY(50), W, ScaleY(75));
  Hint := TNewStaticText.Create(WizardForm);
  Hint.Parent := WizardForm.WelcomePage;
  Hint.AutoSize := False;
  Hint.WordWrap := True;
  Hint.SetBounds(X, H * 54 div 100, W, ScaleY(60));
  Hint.Caption := 'Версия {#Version}  ·  Windows x64' + #13#10 + 'Установка для текущего пользователя';
  Desktop := TNewCheckBox.Create(WizardForm);
  Desktop.Parent := WizardForm.WelcomePage;
  Desktop.SetBounds(X, H * 3 div 4, W, ScaleY(24));
  Desktop.TabOrder := 0;
  Desktop.Caption := 'Создать ярлык на рабочем столе';
  Desktop.Visible := not FileExists(ExpandConstant('{#DesktopLink}.lnk'));
  Desktop.Checked := ExpandConstant('{param:DESKTOP|0}') = '1';
  if Updating then begin
    WizardForm.WelcomeLabel1.Caption := 'Обновить Reffold';
    WizardForm.WelcomeLabel1.Font.Size := 20;
    WizardForm.WelcomeLabel2.Caption := 'Коллекция и настройки сохранятся.';
    Hint.Caption := 'Reffold {#Version}  ·  Windows x64' + #13#10 + 'Ярлыки останутся на месте';
  end;
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if CurPageID = wpWelcome then Confirm := False;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpWelcome then begin
    if Updating then WizardForm.NextButton.Caption := 'Обновить';
    WizardForm.ActiveControl := WizardForm.NextButton;
  end;
  if CurPageID = wpFinished then begin
    WizardForm.FinishedHeadingLabel.SetBounds(WizardForm.WelcomeLabel1.Left,
      WizardForm.WelcomeLabel1.Top, WizardForm.WelcomeLabel1.Width, ScaleY(48));
    WizardForm.FinishedLabel.Font.Size := 10;
    WizardForm.FinishedLabel.SetBounds(WizardForm.WelcomeLabel2.Left,
      WizardForm.WelcomeLabel2.Top, WizardForm.WelcomeLabel2.Width, ScaleY(122));
    WizardForm.RunList.SetBounds(Desktop.Left, Desktop.Top - ScaleY(6), Desktop.Width, ScaleY(58));
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := Available(ExpandConstant('{app}\Reffold.exe'));
  if not Result then SuppressibleMsgBox(Busy, mbError, MB_OK, IDOK);
end;

procedure RemoveMatchingLink(const Path, Target: String);
var
  Shell, Link: Variant;
begin
  if not FileExists(Path) then exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Link := Shell.CreateShortcut(Path);
    if CompareText(Link.TargetPath, Target) = 0 then DeleteFile(Path);
  except
    Log('Could not verify shortcut, leaving it untouched.');
  end;
end;

procedure DeinitializeSetup;
var
  Target: String;
begin
  if Committed or not (WroteMenu or WroteDesktop) then exit;
  Target := ExpandConstant('{app}\Reffold.exe');
  if WroteMenu then RemoveMatchingLink(ExpandConstant('{#MenuLink}.lnk'), Target);
  if WroteDesktop then RemoveMatchingLink(ExpandConstant('{#DesktopLink}.lnk'), Target);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Target, Command: String;
begin
  if Step <> usUninstall then exit;
  Target := ExpandConstant('{app}\Reffold.exe');
  if RegQueryStringValue(HKCU, StartupKey, 'ReferencePocket', Command) and
     (CompareText(Command, '"' + Target + '"') = 0) then
    RegDeleteValue(HKCU, StartupKey, 'ReferencePocket');
  RemoveMatchingLink(ExpandConstant('{#MenuLink}.lnk'), Target);
  RemoveMatchingLink(ExpandConstant('{#DesktopLink}.lnk'), Target);
end;
