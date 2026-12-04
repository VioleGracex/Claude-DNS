[Русский](TECHNICAL.md) · [English](EN/TECHNICAL.md)

# Техническое устройство AGDNS 1.2.0

[README](../README.md) · [Архитектура и карта файлов](ARCHITECTURE.md) · [Инварианты владения](../src/OWNERSHIP.md) · [CLI и пути](INTERFACES.md)

Этот документ объясняет, **как именно** устроены сетевой механизм, жизненный цикл DNS-правил, каталог профилей, разрешение конфликтов, встроенный патчер, диагностика и система обновлений **Antigravity-Gemini DNS (AGDNS) 1.2.0**. Полная карта файлов и 12 инвариантов владения зафиксированы в [ARCHITECTURE.md](ARCHITECTURE.md) и [src/OWNERSHIP.md](../src/OWNERSHIP.md).

---

## 1. Жизненный цикл DNS-настроек и сетевой механизм

AGDNS разделяет чтение и запись: пользовательский интерфейс и неэлевированный координатор никогда не изменяют системные таблицы Windows напрямую. Единственным процессом записи для DNS-политики является встроенный PowerShell-движок `Engine.ps1`, запускаемый через UAC.

### 1.1. Подготовка (`prepare`) и контроль контекста

1. Неэлевированный процесс вызывает `Engine.ps1 -Action prepare` / `status` в режиме одного снимка (`Get-Observation`): читаются `state.json`, локальные правила NRPT, эффективная политика NRPT и DoH-регистрации.
2. Сетевые пробы выполняются через постоянный read-only worker (`--network-worker --session`, `NetworkLifetime.cs` с job object и лимитом `MaximumWorkers = 4`) по JSON-каналу `EngineChannel.cs` — сам `Engine.ps1` не порождает лишние экземпляры EXE.
3. Вычисляется `EvidenceContext.RouteContext` — релевантный контекст маршрута для конкретных подготовленных IP-адресов провайдера (интерфейс Windows и его шлюзы). Событийная подписка `RouteWatcher.cs` (`iphlpapi!NotifyRouteChange2` с коалесценцией всплесков) отслеживает переключения Wi-Fi/Ethernet и VPN-туннелей, не вызывая ложных отказов от второстепенных адаптеров.
4. `PolicyCompiler` компилирует неизменяемый план применения (5 флагов UI сворачиваются в `(EffectiveCore, Gemini, Google)` для совместимости `JC-1`). Пользователю показывается предпросмотр и запрос доверия к провайдеру.

### 1.2. Применение после UAC (`enable`)

Повышенный дочерний процесс получает `--operation-id`, `--prepared-revision`, `--prepared-until-ms`, `--route-expected` и `--not-after-ms`. До любых системных записей:

- родитель записывает маркер `pending-<id>.json` в `%LocalAppData%\AntigravityDnsUnlocker\`;
- дочерний процесс сверяет запущенный образ (`CheckRunningImage`), проверяет ACL/reparse points и SHA-256 извлечённых скриптов (`ScriptStore`), открывает квитанцию `operation-<id>.json` с удержанием handle (`ReceiptHold`) и проверяет истечение `--not-after-ms` (`ELEVATION_EXPIRED`);
- `Engine.ps1` захватывает эксклюзивный `operation.lock` (ACL только `SYSTEM` + `Administrators`, при ошибке ACL — fail-closed `OPERATION_LOCK_ACL_FAILED`);
- под блокировкой **повторно** проверяются провайдер (`Get-Network`), ревизия контекста и маршрут (`--route-expected`). При несовпадении операция прерывается до записи (`ASSISTED_PREVIEW_STALE` / `ASSISTED_PROVIDER_CHANGED`);
- фаза `Applying` коммитится в `state.json` (атомарный temp → `Flush(true)` → compare-and-swap по SHA-256 и монотонной `Generation`) **до первого вызова NRPT/DoH**;
- на **Windows 11** создаются правила NRPT (`Add-DnsClientNrptRule` с `Comment = AgDns:<owner>`, `DisplayName = AgDns <owner>`) и регистрации DoH (`Add-DnsClientDohServerAddress` с `AllowFallbackToUdp=false`); на **Windows 10 (1809+)** без нативных командлетов DoH (`WindowsCapabilities.cs`) создаются правила Plain DNS через NRPT (`--plain`);
- после записи очищается кэш резолвера Windows (`ipconfig /flushdns`), перечитывается эффективная политика и подтверждаются реальные ответы Windows. При совпадении grant-инвариантной идентичности `PreparedIdentity` и свежей `ContextRevision` используется быстрый путь подтверждения без дублирующего `diagnose`.

### 1.3. Восстановление и откат (`restore`)

- `Restore-State` выполняет предварительный dry-run: проверяет каждую запись по тегу `AgDns:<owner>`, имени из журнала и каноническому fingerprint всех полей (`Assert-OwnedRule`).
- Чужие, изменённые извне и общие (`Shared`) DoH-регистрации сохраняются; неоднозначные записи в статусе `Pending` не удаляются без явного решения (`DOH_OWNERSHIP_UNCERTAIN`).
- После подтверждённого снятия собственных правил очищается кэш DNS, откатываются временные правки конфликтов (`RestoreOnDisconnect` из `conflict-backup.json` и `conflict-user-backup.json`), а журнал фиксируется в фазе `Restored` (повторный вызов — идемпотентный no-op).
- Если повышенный процесс был прерван или не оставил терминальную квитанцию, маркер `PendingElevation` блокирует новые подключения до подтверждённого восстановления; доступен также автономный `EmergencyRestore.ps1`.

---

## 2. Профили, замер и failover

Встроенный каталог [`src/app/profiles.json`](../src/app/profiles.json) (`version: "2026.12.01.1"`) содержит **22 активных профиля**:

- **Основной пул (`reserve: false`, 10 профилей):** 5 стандартных (`dns.malw.link` [по умолчанию], `dns.bezmezhau.com`, `free.pereval.top`, `dns.dagami.ru`, `luma.dagami.ru`) и 5 экспериментальных (`dns.dns-ai.ru`, `cf.dns-ai.ru`, `eu.geohide.ru`, `dns.zapret.moe`, `doh.dagami.ru-2053`).
- **Резервный пул (`reserve: true`, 12 профилей):** 4 стандартных (`sync.bezmezhau.com`, `d.webshiftvpn.ru`, `dns.magicdns.ru`, `ad.dagami.ru`) и 8 экспериментальных (`dns.commonnet.work`, `doh.dagami.ru`, `geohide.ru`, `dns.geohide.ru`, `us.geohide.ru`, `dns.wlrus.cfd`, `dns.astracat.ru`, `dns.astracat.network`).
- **Выведенные (`retired`, 2):** `xbox-dns.ru` и `dns.comss.one`. Их идентификаторы не переиспользуются; действующий мост на списанном профиле остаётся видимым и отключаемым.

**Замер (`Benchmark.cs`):**
- Не меняет системную конфигурацию; посылает RFC 8484 DoH-запросы (HTTP/2 на Win11, `RequestVersionOrLower` на Win10) и проверяет TLS-цепочки (с `CertRevocation` OCSP/CRL soft-fail кэшем на 6 часов) к самому провайдеру и к целевым доменам по полученным IP-ответам.
- Параметры: `Attempts = 6`, `RequestTimeoutMs = 2500`, `RetryTimeoutMs = 1200` (для молчащих серверов), общий сетевой бюджет `TotalBudgetMs = 10000`, `MaxParallel = 4`; основные профили измеряются перед резервными.
- Свежесть результатов ограничена **2 минутами** (`Benchmark.Fresh`) и привязана к версии каталога и списку целей. Старая сохранённая история не подменяет свежую проверку.
- **Трёхступенчатый failover (`Switch.cs`):** при подборе альтернативы последовательно проверяются Top-3 свежего замера → остальные основные профили (`!Reserve`) → резервный пул (`Reserve`). Подтверждённые (`!Experimental`) профили с вердиктом «Работает» всегда ранжируются выше экспериментальных.

---

## 3. Сосуществование правил, разрешение конфликтов и запасной режим `hosts`

`Engine.ps1` (`Analyze-DnsRules`) классифицирует внешние политики Windows до записи:

- **Непересекающиеся правила, адаптерный DNS и более широкие родительские правила** (например, `.` при точных хостах AGDNS) сосуществуют за счёт longest-match приоритета Windows NRPT.
- **Совместимое стороннее правило** для того же namespace повторно используется без дублирования и не удаляется при отключении.
- **Устаревшие собственные правила AGDNS** при `Absent`/`Restored` журнале очищаются автоматически (`AutoSafe`).
- **Адаптивный частичный мост (`PARTIAL_BRIDGE_ACTIVE`):** если стороннее локальное правило NRPT перекрывает лишь часть целей, мост может подключиться для свободных доменов, показать пропущенные цели и предложить расширение до полного охвата после снятия конфликта.
- **Интерактивное устранение конфликтов (`ConflictResolver.cs`, `resolve-conflicts` / `rollback-conflicts`):**
  - Обнаруживает 9 слоёв (`Nrpt`, `Hosts`, `Doh`, `Port53`, `Firewall`, `Zapret`, `Vpn`, `Proxy`, `Routing`).
  - Разделяет уровень серьёзности: `Info`, `AutoSafe`, `Blocking` (требует согласия и бэкапа) и `HardPolicy` (GPO NRPT, явные outbound Block-правила Windows Firewall, строгий kill switch VPN — никогда не отключаются в обход администратора).
  - При `DefaultOutboundAction=Block` в активном профиле Firewall может добавить точечные правила Allow для выбранного провайдера (443 для DoH, UDP/TCP 53 для `Dnscache` в режиме Plain DNS).
  - Сохраняет снимки в `conflict-backup.json` (системные, в `%ProgramData%`) и `conflict-user-backup.json` (пользовательские: WinINET proxy, IDE proxy, Zapret `exclude-user` в `%LocalAppData%`). При откате проверяет отсутствие сторонних правок (`DOH_CHANGED_INDEPENDENTLY` / `NRPT_CONFLICT`).
- **Запасной режим `hosts` (`ALT_HOSTS_ACTIVE`):** применяется при жёсткой блокировке NRPT (`NRPT_GPO_CONFLICT`, строгий kill switch AmneziaVPN) либо как автоматический каскад на Windows 10 при недоступности порта 53. Резолвит выбранные точные хосты по DoH, валидирует TLS до полученных IP и записывает их исключительно в изолированный маркерный блок `# AGDNS_ALT_HOSTS_BEGIN..END` в `%SystemRoot%\System32\drivers\etc\hosts` (без изменения `state.json` и без перезаписи пользовательских записей; поддерживает снятие `ReadOnly` и ретраи при временной блокировке антивирусом).

---

## 4. Встроенный патчер (`Patcher*.cs`)

Модуль патчера полностью независим от DNS-моста (отдельные файлы, блокировка, журнал и каталог хранения):

- **Цели и правила (`PatcherSpec.cs`):**
  1. `antigravity-ls-region-x64` — бинарная замена фиксированной длины (`BinaryFixedLength`) в `resources\bin\language_server.exe` (x64).
  2. `antigravity-ide-region-js` — текстовая/regex-замена (`TextReplace`) в `resources\app\out\main.js` с последующей очисткой Electron JS-кэшей.
  3. `agy-cli-eligibility-x64` — бинарная замена фиксированной длины в `agy.exe` (x64).
- **Изолированный контур (`PatcherJournal.cs`, `PatcherExecutor.cs`):** `%ProgramData%\AntigravityDnsUnlocker\patcher\` (`patcher-journal.json` с CAS и `Generation`, `patcher.lock`, резервные копии оригиналов `backups\<ORIG_SHA256>.bin`, квитанции `receipts\`) и per-user latch `%LocalAppData%\AntigravityDnsUnlocker\patcher-pending\`.
- **Защитные инварианты:**
  - Все файловые операции проверяют reparse points через Win32 handle `FILE_FLAG_OPEN_REPARSE_POINT` (`REPARSE_POINT_REJECTED`).
  - Правила, содержащие запрещённые идентификаторы обхода авторизации (`hasValidAuth`, `isChannelChanged`), отклоняются валидатором (`AUTH_BYPASS_RULE_FORBIDDEN`).
  - При несовпадении версии или сигнатуры патчер завершается fail-closed (`NoVerifiedRuleForBuild`), не записывая ничего.
  - Модификация подписанных исполняемых файлов сторонних клиентов нарушает их цифровую подпись Authenticode (`PatchSignatureState.InvalidOrTampered`), что отображается в UI и CLI `--patcher-scan`.

---

## 5. Диагностика Doctor и система обновлений

### 5.1. Диагностика Doctor (`Doctor.cs`, `Interference.cs`, `SupportReport.cs`)

`Doctor.Evaluate` — чистая детерминированная функция по 10 фиксированным слоям: `network`, `journal`, `rules`, `conflicts`, `port53`, `provider`, `answers`, `tls`, `vpn`, `browser`. Каждый вывод привязан к `ContextRevision`, источнику и сроку актуальности. `Interference.cs` собирает неинвазивные сигналы о процессах (`winws`, `ag_dns`, `AmneziaVPN`), службах (`zapret`, `WinDivert*`, `Amnezia*`), ключах kill switch / split tunneling, proxy-переменных и настройках IDE (только имена ключей, без значений секретов). Оверлей «Логи» (`MainForm.Logs.cs`) редактирует секреты регулярными выражениями, а `SupportReport` открывает редактируемый предпросмотр.

### 5.2. Система обновлений (`UpdateChecker.cs`, `Program.cs`, `MainForm.Info.cs`)

Работает для версий **`1.2.0 → 1.2.1+`** (обновление `1.1.0 → 1.2.0` — вручную):

1. Проверка `api.github.com/repos/narechiyaprincess/Antigravity-Gemini-DNS/releases/latest` (таймаут 10 с, лимит 256 КиБ, сравнение SemVer с числовыми prerelease-сегментами).
2. Подбор ассета `AntigravityGeminiDns-<ver>-win-x64.zip` (или EXE) и контрольной суммы (`SHA256SUMS.txt` или `assets[].digest`).
3. Загрузка по HTTPS (порт 443, лимит 150 МиБ, макс. 5 редиректов строго по allowlist хостов GitHub: `github.com`, `objects.githubusercontent.com`, `release-assets.githubusercontent.com`, `github-releases.githubusercontent.com`).
4. Потоковая проверка SHA-256 (fail-closed при отсутствии/несовпадении хеша), распаковка с защитой от Zip Slip, валидация заголовка PE32+ x64 и пробный запуск распакованного EXE с `--version`.
5. Выбор staging-каталога: `%LocalAppData%\AntigravityDnsUnlocker\updates` для обычного пользователя или защищённый `%ProgramData%\AntigravityDnsUnlocker\updates` при повышенном запуске (устранение TOCTOU).
6. Атомарная замена через `--apply-update`: ожидание выхода родительского PID с проверкой времени старта (`--update-parent-start`), замена EXE с резервной копией и ретраями (`15 × 300 мс`), запуск обновлённого EXE и контроль немедленного падения в течение `1500 мс` (при ошибке — откат и запись в `last-update-error.log` для уведомления при следующем старте). После успешного запуска временный staging очищается через `--post-update-cleanup`.

---

## 6. Реальные границы совместимости и проверки

- **Подтверждённый автоматизированный контур:** `test.ps1 -Mode STANDARD` (27 шагов), `SELF_TEST` (3384 проверки), `ALL_CONTRACTS` (858 проверок), `ENGINE_PS` (734 проверки под tripwire + совместимость журнала `JC-1`), `CONFLICT_RESOLUTION` (73 проверки), `E2E_OFFLINE` (437/437, `HostUnchanged=true`), UI/DPI (96–192 DPI × RU/EN) + `--ui-stress`, детерминированная сборка `Release` ×5 и read-only нативные проверки CLI на Windows 11 x64.
- **Границы автоматизации:** офлайн-тесты не заменяют интерактивную UAC-приёмку на живой системе, проверку на физической Windows 10 и проверку авторизованного доступа конкретной учётной записи к серверам Google/Antigravity.
- **Исключённые экспериментальные компоненты:** тестовый стенд (`OfflineTests*`, `UiSurfaceCheck*`) и служба-брокер (`Broker*`, [src/BROKER.md](../src/BROKER.md)) полностью вынесены из публичного Release EXE (отвечают кодом `3`). Подробности локального подписанного каталога и ограниченных сетевых проб: [src/CATALOG.md](../src/CATALOG.md), [src/SCENARIO-PROBES.md](../src/SCENARIO-PROBES.md), [src/ASSISTED.md](../src/ASSISTED.md).
