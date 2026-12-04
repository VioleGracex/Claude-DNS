# Архитектура

Приложение — UI и оркестратор. PowerShell-движок управляет политикой моста, а проверку DoH/TLS и Windows DNS
запрашивает по каналу у приложения. Обычный и повышенный автозапуск имеют отдельные точки входа и права.

## Слои

```
┌──────────────────────────── AntigravityGeminiDns.exe (net10.0-windows, WinForms) ────────────────────────────┐
│ Program.cs          CLI-диспетчер, scope-флаги, Engine()/Elevate(), AppIdentity, пути, JsonOptions          │
│ MainForm*.cs        окно (5 вкладок: мост, замер + оверлей «Логи», патч, настройки, инфо; 5 профилей служб)  │
│ AssistedNative.cs   prepare → preview → UAC → enable → verify; согласие провайдера, revision-окно            │
│ Recovery.cs         PendingElevation (маркеры), ReceiptHold (квитанции), TerminateChild, CheckCim, журнал    │
│ ScriptStore.cs      ресурсы → защищённый каталог, ACL/owner/reparse, SHA-256 перед запуском                   │
│ EngineChannel.cs    канал движку: JSON-строки на stderr/stdin (system, system-batch, network, route)          │
│ Network.cs          DNS/DoH HTTP/2, TLS-валидация, SystemQuery_W, Wire.ProbeAsync                             │
│ NetworkWorker.cs    read-only worker: один процесс на операцию (`--network-worker [--session]`)               │
│ NetworkLifetime.cs  admission (4), job object, kill-on-close, bounded pipes, drain (`EffectiveCore`)        │
│ PolicyCompiler.cs   компиляция запроса в политику (NRPT/DoH), trust/capabilities                             │
│ SignedCatalog.cs    подпись каталога, provenance; Catalog.cs — валидация профилей (exact-host cap 8)        │
│ Patcher*.cs         независимый Application Patcher (Spec, Scanner, Journal CAS, Executor, Cli); own vault   │
│ UpdateChecker.cs    обновления через GitHub Releases (HTTPS, SHA-256, PE x64, `--apply-update` с откатом)    │
│ WindowsCapabilities определение сборки Win10 (1809+) / Win11 x64, DoH/NRPT-возможностей и DWM-хрома          │
│ Health/Doctor/…     диагностика (`Evidence` вкл. VPN Tunnel), Benchmark (MaxParallel 4), отчёт с редакцией   │
└─────────────────────────────────────────────────────────────────────────────────────────────────────────────┘
                                        │ Process.Start(powershell -File Engine.ps1 -Action …)
                                        ▼
┌─────────────────────────────── Engine.ps1 (Windows PowerShell 5.1) ─────────────────────────────────────────┐
│ единственный writer: NRPT (Add/Remove-DnsClientNrptRule), DoH (Add/Remove-DnsClientDohServerAddress)          │
│ operation.lock (эксклюзивный handle) · state.json (CAS + Generation) · state.previous.json                    │
| actions: status | diagnose | prepare | enable | restore | resolve-conflicts | rollback-conflicts | lease-*    │
│ read-only session: `-ReadOnlySession` (nonce + sequence, без мутаций)                                        │
└─────────────────────────────────────────────────────────────────────────────────────────────────────────────┘
```

## Потоки

**Подключение (assisted).**
`prepare` (неэлевированный) читает состояние/правила/effective policy одним снимком → компилирует политику →
показывает предпросмотр и согласие провайдера → `Elevate("enable", …)` с `--prepared-revision`,
`--prepared-until-ms`, `--route-expected` → элевированный child под `operation.lock` **заново** проверяет
провайдера (`Get-Network`), ревизию контекста и route; при совпадении пишет правила/DoH и журнал, читает
эффективную политику, чистит DNS-кеш, возвращает статус из операции.

**Отключение.** `Elevate("restore")` → `Restore-State`: сверка intent'ов с живыми правилами (`Assert-OwnedRule`),
удаление только своих, сохранение используемых чужими потребителями DoH, журнал → `Restored`. Ручной
restore после изменения очищает DNS-кэш и возвращает результат. Повторный restore и отсутствующий журнал дают no-op.
Компенсация неудачного Apply очищает кэш после подтверждённого снятия собственных NRPT-правил. Managed restore требует успешной инвалидации до фиксации `Restored`.

**Чтение статуса.** `Engine("status")` (неэлевированный) → `Read-State` + `Get-Rules` + `Get-Effective` одним
снимком (`Get-Observation`) → JSON. Движок ничего не пишет.

**Сеть.** `NetworkLifetime.OpenSession()` на операцию → один `--network-worker --session`; запросы
коррелируются по `Id`, каждый несёт свой endpoint/pin/TLS-контекст; ответы движку отдаёт `EngineChannel`
(движок больше не запускает exe сам).

**Подключение моста и прямой маршрут.** Кнопка «Подключить мост» запускает режим `Native` для выбранного профиля. Применение зависит от согласия пользователя, предварительной проверки провайдера, состояния DNS-политики и проверки результата после UAC. CLI `--assisted-connect` использует Direct-first, а `--assisted-direct` проверяет только прямой путь. Результат `TRANSPORT_ONLY` подтверждает сетевой пробник, а доступ авторизованного приложения требует отдельной проверки. В статусе отключённого моста поле `Resolver` пустое. Поле `Template` может содержать шаблон выбранного кандидата.

**Сосуществование правил DNS.** `Engine.ps1` (`Analyze-DnsRules`, `Get-NamespaceRelation`, `Test-ForeignRuleCompatible`, `Remove-StaleAgdnsRules`) различает несколько сценариев сетевой конфигурации Windows:
- адаптерный DNS и непересекающиеся правила NRPT сосуществуют без изменений;
- более общие локальные правила NRPT (например `.`, `.googleapis.com` при точных хостах) сосуществуют за счёт longest-match приоритета Windows NRPT;
- совместимое локальное стороннее правило для того же namespace (совпадающие проверенные серверы, безопасные флаги, валидный DoH) повторно используется без дублирования и сохраняется при отключении;
- устаревшие правила с подтверждённой подписью AGDNS (`Comment = AgDns:<owner>`, `DisplayName = AgDns <owner>`) при `Absent`/`Restored` журнале очищаются автоматически без затрагивания чужих правил;
- **Активное разрешение конфликтов и запасной режим (`ConflictResolver.cs`, `ConflictResolveForm.cs`, `Engine.ps1` `resolve-conflicts`/`rollback-conflicts`):** при активных сторонних ограничениях (NRPT с `AG_UNLOCKER_NRPT_V2` и `ag_dns.exe`, `hosts`, DoH-записи, правила Outbound Block Windows Firewall, неисключённый `winws/zapret`, неработающий локальный прокси, `NRPT_GPO_CONFLICT` или strict kill switch AmneziaVPN) пользователь может просмотреть точный слой конфликта, подтвердить точечное устранение с резервированием в `conflict-backup.json` / `conflict-user-backup.json` и автоматическим откатом при отключении (`restore`), либо включить ограниченный выбранными хостами запасной режим `hosts` (`# AGDNS_ALT_HOSTS_BEGIN..END`) с проверкой DoH+TLS и без изменения `state.json` (`JC-1`);
- движок классифицирует блокирующие конфликты до записи (`HOSTS_CONFLICT`, `NRPT_GPO_CONFLICT`, `NRPT_CONFLICT`). Снимок подключения указывает затронутые цели NRPT в `ConflictTargets`. При совмещении точной цели с суффиксной точное совпадение остаётся видимым как `SameNamespace`. При несовпадении ответов Windows после записи движок выполняет откат. Код `VPN_DNS_BLOCKED` указывает на несовпадение с признаками возможного влияния активного VPN.
`Health.cs` и `Switch.cs` перепроверяют симптомы и могут предложить другой профиль (при подтверждённой проверке Doctor с `Ready`/`LikelyReady` и `EvidenceCompleteness.Complete` главное окно показывает «Мост подключён» зелёным цветом, при предупреждениях или частичном срабатывании — «Мост подключён частично» янтарным цветом, а кнопка «Подробнее» / «Подробнее о конфликте» открывает детали). В собственных регистрациях DoH `AllowFallbackToUdp=false`. `LiveBootstrapNet.Resolvers` исключает `Experimental` и retired-pin профили из bootstrap cross-check. `Evidence.cs` учитывает активные VPN/TUN `Tunnel`-интерфейсы, отсекая только пассивные Teredo-туннели (`2001:0:`/`fe80:` не на primary). `Benchmark.cs` ограничивает параллелизм на живом транспорте `MaxParallel = 4` (`NetworkLifetime.MaximumWorkers`) и позволяет custom-профилям без пинов резолвиться через `SavedAddrs`/`AddressResolver`. `Doctor.cs` привязывает доказательства к источнику, времени и ревизии сети/политики. Обнаруженный VPN или Secure DNS — предупреждение об отличающемся пути клиента.

## Независимость слоёв и честный NRPT scope

- **DNS Bridge и Application Patcher независимы.** Мост (`Engine.ps1` + `AssistedNative` + `Recovery`) управляет исключительно Windows DNS policy (`state.json`, `operation.lock`, `pending-<id>.json`). Clean-room Patcher (`Patcher*.cs` + вкладка `Патч` в `MainForm.Patch.cs`) имеет собственный изолированный контур (`%ProgramData%\AntigravityDnsUnlocker\patcher\`, `patcher-journal.json` с CAS/Generation, `patcher.lock`, SHA-256 `backups\`, `PatcherPendingLatch` в `patcher-pending\`), проверяет пути через handle `FILE_FLAG_OPEN_REPARSE_POINT`, очищает Electron JS caches для JS-целей и работает fail-closed (`NoVerifiedRuleForBuild`) без обхода auth/подписок или серверных 403/500. DNS-мост не изменяет файлы приложений; Patcher не изменяет DNS/NRPT.
- **5 профилей UI и реальные границы NRPT (`profiles.json`, `Program.cs`, `AppSettings.cs`).**
  - В окне, `settings.json` и `ConfigFile` независимо хранятся 5 флагов: `Core` (`Antigravity`), `Ide` (`Antigravity IDE`), `Cli` (`CLI (agy)`), `Gemini` (`Gemini Desktop`), `Google` (`Браузер / Browser`); старые конфиги без `Ide`/`Cli` наследуют `Core`.
  - Профили ядра (`Core`, `Ide`, `Cli`) разделяют общий базовый набор точных доменов `targets` (`daily-cloudcode-pa.googleapis.com`, `generativelanguage.googleapis.com`) через `Program.EffectiveCore` (`Core || Ide || Cli`). Это сохраняет совместимость журнала 1.1.0 (`JC-1`) и избавляет от лишнего UAC-переподключения, если `(EffectiveCore, Gemini, Google)` не изменились.
  - `Gemini` добавляет `geminiTargets` (`gemini.google.com`, `geminiweb-pa.clients6.google.com`); `Google` (`--browser`) добавляет суффиксы пространств имён `googleTargets` (`.google.com`, `.googleapis.com`, `.gstatic.com`, `.googleusercontent.com`, `.google`). При выборе одного лишь «Браузера» точных хостов в NRPT нет — предполётная DNS/TLS-проверка выполняется по точным доменам каталога (`Program.Hosts`).

**Автозапуск.** `AutostartHelper` (в `Program.cs`) обслуживает обычный HKCU Run. `StartupProtocol.cs` ведёт admission, pending и терминальные квитанции повышенного запуска. `ElevatedStartup.cs` проверяет владельца задачи и защищённую копию (нормализуя ACL папки через `EnsureProtectedInstallDir` и корректно отсеивая унаследованный `InheritOnly` `CREATOR OWNER` из `Program Files`). Флаг `-Autostart` в `Engine.ps1` сохранён для совместимости сценариев (`t5_release_1_3.ps1`). Только подтверждённый исход завершает согласование обычного и повышенного запуска. Дочерний процесс, запущенный отдельно через UAC, сохраняет неопределённый исход до подтверждения своей работы. `AppSettings.SaveTo` выполняет durable write (`FileOptions.WriteThrough` + `Flush(true)` перед заменой).

**Доставка.** Самодостаточный portable EXE. Повышенный автозапуск дополнительно хранит защищённую копию.
Сценарий ухода — отключить мост, сверить состояние, выключить используемые варианты автозапуска, выйти и удалить
свою portable-копию. Автозапуск другой копии, неожиданный Task Scheduler или retained DoH требуют проверки состояния.

## Инварианты

1. **Один writer для штатного моста.** `Engine.ps1` под `operation.lock`, открытым с `FileShare.None`.
   Отдельный `EmergencyRestore.ps1` — ручной путь при недоступном штатном восстановлении, с теми же границами ownership.
2. **Журнал = authority.** `state.json` пишется целиком (temp → `Flush(true)` → atomic replace) с CAS по
   SHA-256 последних прочитанных/записанных байтов и монотонной `Generation`; чужая правка → `STATE_CHANGED_CONCURRENTLY`.
   Квитанция операции создаётся `CreateNew` и держится открытой до терминального исхода (`ReceiptHold`).
3. **Staged-скрипты.** ACL: SYSTEM/Administrators — full, Users — read/execute, owner SYSTEM/Administrators;
   `EnsureProtectedDirectory` переприменяет правила и отказывает на reparse point. SHA-256 каждого файла
   сверяется перед **каждым** запуском PowerShell (`SCRIPT_TAMPERED`).
4. **«Запущенный файл = прочитанный по имени».** `CheckRunningImage`: байты по `Environment.ProcessPath`
   сравниваются с образом, отображённым ядром; файл, который существует, но не читается, — отказ, а не пропуск.
5. **UAC.** Родитель не запускает мутацию, если WMI не отвечает (`--preflight`), помечает операцию до UAC
   (`pending-<id>.json`), ребёнок отказывается после `--not-after-ms` (`ELEVATION_EXPIRED`) — до записи.
6. **Revision-окно.** `ASSISTED_PREVIEW_STALE` (контекст/route изменились), `ASSISTED_PROVIDER_CHANGED`
   (validated set ≠ prepared set), `ASSISTED_PREVIEW_EXPIRED`, `ASSISTED_PREVIEW_INVALID`.
7. **Bounded refusal.** Управляемый process tree должен завершиться и освободить потоки до terminal receipt.
   Для UAC/Scheduler без доказательства quiescence остаётся pending или unconfirmed.
8. **Скрипты не кэшируются.** Кэшируется только хеш staged **exe** по `(length, mtime)` — граница: писать в
   защищённый каталог может только администратор.

## Карта файлов (src/app)

| Файл | Роль |
| --- | --- |
| `Program.cs` | `Main`, CLI, `--help`, scope (`Core`, `Ide`, `Cli`, `Gemini`, `Google`, `EffectiveCore`), `Engine`, `Elevate`, `AppIdentity`, `PendingElevation` |
| `AppSettings.cs`, `ConfigFile.cs` | локальные настройки 5 профилей, legacy-наследование `Ide`/`Cli`, durable `SaveTo` (`Flush(true)`), экспорт/импорт конфигурации |
| `Engine.ps1`, `Integration.ps1`, `EmergencyRestore.ps1` | движок NRPT/DoH-мутаций, `state.json`, `operation.lock`, read-only session, `TARGET_TLS_FAILURE`; интеграция и аварийное восстановление |
| `ScriptStore.cs` | staging ресурсов, ACL/owner/reparse, SHA-256 перед запуском, `CheckRunningImage` |
| `EngineChannel.cs`, `Network.cs`, `NetworkWorker.cs`, `NetworkLifetime.cs`, `CertRevocation.cs`, `PerfLog.cs` | IPC-канал движку, `Wire` DNS/DoH HTTP/2/TLS-пробы (`Network.cs`), отзыв сертификатов, read-only сетевой worker (admission 4) и phase-трассировка |
| `Assisted*.cs`, `PolicyCompiler.cs`, `PolicyContracts.cs`, `ConnectionTrust.cs`, `PrepareReader.cs` | assisted-поток, компиляция политики, trust/direct-first (`hosts.Length > 0`), snapshot prepare reader |
| `Recovery.cs`, `CrashGuard.cs` | `PendingElevation`, `ReceiptHold`, drain, чтение журнала, ручные шаги восстановления и учёт падений |
| `Catalog.cs`, `SignedCatalog.cs`, `RuntimeCatalog.cs`, `CatalogCli.cs`, `profiles.json` | каталог профилей (основной и компактно раскрываемый резервный пул, лимит exact targets 8), provenance/подпись, локальный тестовый каталог (`--catalog-local-*`) |
| `PatcherSpec.cs`, `PatcherScanner.cs`, `PatcherJournal.cs`, `PatcherExecutor.cs`, `PatcherCli.cs` | clean-room Application Patcher (`Antigravity`, `Antigravity IDE`, `CLI agy`), reparse-безопасный ввод/вывод, CAS-журнал и vault, UAC-лач |
| `MainForm*.cs` (вкл. `MainForm.Patch.cs`, `MainForm.Session.cs`, `MainForm.Service.cs`, `MainForm.Info.cs`), `UiKit*.cs`, `CompactDialog.cs`, `DoctorForm.cs`, `ProviderConsentForm.cs`, `ReportPreviewForm.cs`, `*UiServices.cs`, `TrayColor.cs`, `Lang.cs`, `Messages.cs` | WinForms UI (5 вкладок: Мост, Замер + оверлей «Логи», Патч, Настройки, Инфо; 5 профилей служб в 2 ряда), компоненты, сервисы UI, цвета трея, RU/EN-словарь, таблица кодов |
| `UpdateChecker.cs`, `WindowsCapabilities.cs` | жизненный цикл обновлений через GitHub Releases (HTTPS, SHA-256, PE x64, `--apply-update` с откатом); runtime-определение Win10 (1809+) / Win11 x64 |
| `Health.cs`, `Doctor.cs`, `Benchmark.cs`, `Speed.cs`, `Switch.cs`, `Probing.cs`, `AnswerSanity.cs`, `LocalPort53.cs`, `Browsers.cs`, `Evidence.cs`, `Connect.cs`, `ScenarioProbes.cs`, `ScenarioDns.cs`, `SupportReport.cs` | здоровье, самодиагностика, замер (`MaxParallel = 4`), выбор профиля, проверка портов/браузеров/ответов/ревизии (вкл. VPN `Tunnel`), редактируемый отчёт |
| `ElevatedStartup.cs`, `StartupProtocol.cs`, `StartupProcess.cs` | повышенный автозапуск по задаче планировщика и протокол согласования с `HKCU\...\Run` |
| `Broker*.cs` | экспериментальный брокер (D-3) — **вне релиза** (`BROKER_NOT_IN_RELEASE`, только тестовая сборка) |
| `OfflineTests*.cs` (вкл. `OfflineTests.Patcher.cs`), `SyntheticScenarios.cs`, `UiSurfaceCheck*.cs` | стенд тестирования (`TESTS`, вкл. `IClipboard` seam) — **вне релиза** (`TEST_STAND_NOT_IN_RELEASE`) |

## Где что лежит в системе

| Путь | Что |
| --- | --- |
| `%ProgramData%\AntigravityDnsUnlocker\` | `state.json`, `state.previous.json`, `conflict-backup.json`, `operation.lock`, `bin\<hash16>\`, `receipts`, `operation-<id>.json`, защищённые startup receipts в `startup\` и изолированный vault патчера `patcher\` (`patcher-journal.json`, `patcher.lock`, `backups\`, `receipts\`) |
| `%LocalAppData%\AntigravityDnsUnlocker\` | `settings.json`, `conflict-user-backup.json`, `pending-<id>.json`, `last-operation.json`, `bin\<hash16>\`, admission в `startup\` и latch патчера `patcher-pending\` |
| `%ProgramFiles%\Antigravity-Gemini DNS\` | защищённая копия EXE для повышенного автозапуска и `startup.lock` |
| `HKCU\Software\AgDnsTest` | фикстуры тестов (самотест создаёт и удаляет) |
| `HKCU\…\Run` | автозапуск (`AntigravityDnsUnlocker`) |
| Планировщик | задача `Antigravity-Gemini DNS Elevated Logon` (по желанию, highest run level) |

Подробности и все флаги — [INTERFACES.md](INTERFACES.md).
