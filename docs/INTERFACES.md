# Интерфейсы: CLI, окружение, пути, доступы

> **Нет HTTP-эндпоинтов и нет `.env`.** Это портативное Windows-приложение, а не сервис: внешние адреса — это
> DoH-шаблоны и IP провайдеров из `profiles.json` (а также GitHub Releases API для проверки обновлений), «эндпоинты» для эксплуатации — команды exe, переменные
> окружения для сборки/тестов и пути в `%ProgramData%`/`%LocalAppData%`. Секретов в репозитории нет
> (ключ подписи каталога не входит — см. [COMPATIBILITY-IDENTIFIERS.md](COMPATIBILITY-IDENTIFIERS.md)).

## Команды продукта (релизный exe)

| Команда | Что делает | Нужен админ |
| --- | --- | --- |
| *(без аргументов)* | открыть окно | нет |
| `--status` / `--diagnose` | JSON-статус / диагностика моста (чтение) | нет |
| `--enable [--repair]` / `--restore` / `--resolve-conflicts` / `--rollback-conflicts` | поставить / снять мост; устранить / откатить сетевые конфликты | **UAC** |
| `--network [--servers <csv>] [--template <url>] [--profile <имя>] [--plain]` | preflight провайдера (чтение) | нет |
| `--preflight` | проверка CIM/WMI перед запросом UAC | нет |
| `--doctor` | самодиагностика по 10 слоям (JSON; коды возврата 0/1/2) | нет |
| `--port53` | список обнаруженных локальных TCP/UDP listeners на 53 (JSON), IPv4/IPv6, exit 1 при наличии | нет |
| `--profiles-list` / `--codes-list` | каталог профилей (22 профиля) / таблица сообщений | нет |
| `--bootstrap <host\|url>` / `--bootstrap-resolvers <host>` | найти адреса и проверить / показать план | нет |
| `--benchmark [--attempts N] [--budget S] [--only …] [--no-history]` | замер провайдеров (сеть) | нет |
| `--autostart-status\|-enable\|-disable` | автозапуск (HKCU Run) | нет |
| `--config-export <file>` / `--config-import <file>` | настройки одним JSON (`agdns-config`) | нет |
| `--recovery-instructions <state.json\|->` | ручные шаги восстановления (текст) | нет |
| `--verify-scripts` / `--export-scripts <dir>` | проверить staged-скрипты / выгрузить их | нет |
| `--version` / `--help` | версия / справка (релиз скрывает `#if TESTS`-команды) | нет |
| `--antigravity`, `--ide`, `--cli`, `--gemini-desktop` (`--gemini`), `--browser`, `--no-core`, `--google` | выбор из 5 профилей служб (`--google` — устаревший алиас `--gemini` + `--browser`) | — |
| `--patcher-scan [--patcher-rules <file>] [--patcher-vault <dir>] [--patcher-pending-root <dir>] [--patcher-test-root <dir>]` | скан состояния целей патчера (`antigravity`, `ide`, `cli`), только чтение | нет |
| `--patcher-dry-run <antigravity\|ide\|cli> [--rule <id>] [--patcher-test-root <dir>]` | предпросмотр байтовых/текстовых правок без записи | нет |
| `--patcher-apply <antigravity\|ide\|cli> --rule <id> [--expected-hash <sha256>]` | применить проверенное правило с резервной копией в vault и очисткой кэша | **UAC** (если нет прав записи) |
| `--patcher-restore <antigravity\|ide\|cli>` | откатить цель по хешу оригинала из vault | **UAC** (если нет прав записи) |
| `--catalog-local-ui\|status\|import\|rollback <dir> <roots.json> [<signed.json>]` | локальный тестовый подписанный каталог (без изменения native policy и TrustGrant) | нет |
| `--minimized` | окно свёрнутым (для автозапуска) | нет |

Служебные (вызывает только сам продукт): `--network-worker [--session]`, `--integration`,
`--operation-id <32hex> --not-after-ms <ms> [--prepared-revision <64hex> --prepared-until-ms <ms> --route-expected <64hex>]`,
`--elevated-startup-enable|disable|xml`, `--patcher-elevated-apply|restore <target> --operation-id <id> --not-after-ms <ms>`,
`--apply-update --update-target <exe> --update-pid <pid> [--update-parent-start <ticks>] --update-expected-sha <64hex> [--update-minimized]`,
`--post-update-cleanup <stage-dir>`, `--assisted-*`, `--scenario-probe-*`, `--policy-*`.

## Команды тестового exe (`src/tests`)

`--self-test` (`OFFLINE_WIRE_PASS`, включает тесты патчера, конфликт-резолвера и updater), `--all-contract-tests [assembly]`, `--conflict-resolution-test`, `--ui-smoke <png> [--states] [--en] [--dpi N] [--bench]`,
`--ui-surfaces`, `--ui-stress`, `--benchmark-synthetic <json>`, `--bootstrap-synthetic|alternative-synthetic|health-synthetic|connect-synthetic <json>`,
`--prepare-reader-test|live-test`, `--network-lifetime-test`, `--route-contract-test`, `--transport-comparison-test`,
`--semantic-trust-test`, `--catalog-evidence-test`, `--benchmark-coverage-test`, `--catalog-contract-test`,
`--assisted-contract-test`, `--scenario-contract-test`, `--policy-contract-test`, `--foundation-test`,
`--elevated-ui-contract-test`, `--autostart-ui-contract-test`, `--autostart-registry-contract-test`, `--autostart-registry-fixture <dir>`,
`--startup-protocol-contract-test`, `--startup-process-contract-test`, `--startup-runner-parent-fixture <dir>`,
`--uikit-boundary-contract-test`, `--ui-session-contract-test`, `--ui-seam-contract-test`, `--trust-dependency-contract-test`,
`--durable-path-contract-test`, `--recovery-ui-contract-test`, `--mutation-ui-contract-test`, `--diagnostic-ui-contract-test`,
`--read-ui-contract-test`, `--browser-contract-test`, `--legacy-admission-test`, `--legacy-expired-admission-test`,
`--prepare-reader-fixture <a b>`, `--prepare-reader-parent-fixture <dir>`, `--patcher-test-root <dir>`.

Релизный exe на все эти команды отвечает `TEST_STAND_NOT_IN_RELEASE` (код 3), на `--broker-*` —
`BROKER_NOT_IN_RELEASE` (код 3).

## Переменные окружения

| Переменная | Где | Смысл |
| --- | --- | --- |
| `AGDNS_DOTNET` | сборка | путь к `dotnet` (иначе из PATH) |
| `AGDNS_MIN_FREE_GB` | сборка | минимум свободного места (по умолчанию 10 ГБ) |
| `AGDNS_EXE` | E2E/тиры | путь к **релизному** exe под проверкой |
| `AGDNS_TEST_EXE` | E2E/тиры | путь к тестовому EXE. `verify.ps1` задаёт его вместе с SHA и размером. Registry fixture требует проверенный стенд |
| `AGDNS_TEST_STAGING_ROOT` | тесты | абсолютный корень staging для `ScriptStore` (в элевированном процессе игнорируется) |
| `AGDNS_PERF` | диагностика | включить локальный журнал фаз (schema 2, tab-separated) в указанный файл на fixed-диске |
| `AGDNS_ENGINE_TRIPWIRE` | ENGINE_PS | путь к файлу с tripwire-функциями |
| `AGDNS_ENGINE_EXPECTED_GAPS` | ENGINE_PS | ожидаемое число `GAP`-строк |
| `AGDNS_TEST_PSMODULEPATH`, `AGDNS_TEST_RUN_KEY` | E2E | изоляция модулей/ключа фикстур в тестах |
| `AGDNS_FAKE_CIM`, `AGDNS_FAKE_CIM_LOG` | Doctor-фикстуры | подмена CIM-ответов в тестах |
| `AGDNS_PREPARE_FIXTURE_MARKER`, `AGDNS_PREPARE_FIXTURE_NAMESPACE` | E2E | маркеры фикстуры prepare-reader |
| `AGDNS_RESOURCE_FIXTURE_FAIL` | E2E | имитация отказа ресурса |
| `AGDNS_UI_CAPTURE` | UI-смок | куда складывать кадры |
| `AGDNS_SKIP_UI_STRESS` | E2E / `test.ps1` | при `1` пропускает `--ui-stress` внутри `run_offline_e2e_tests.ps1` (используется в `STANDARD`, остаётся обязательным в `RELEASE`/`verify.ps1`) |

Ни одна из них не нужна для обычной работы; все — сборка/стенд.

## Пути и системные объекты

| Объект | Значение |
| --- | --- |
| `%ProgramData%\AntigravityDnsUnlocker\` | `state.json`, `state.previous.json`, `conflict-backup.json`, `operation.lock`, `bin\<sha16>\`, `receipts\`, `operation-<id>.json`, `updates\` (staging для elevated updater); ACL: SYSTEM + Administrators full, owner Administrators. Изолированный каталог патчера `patcher\`: `patcher-journal.json` (CAS), `patcher.lock`, `backups\<ORIG_SHA256>.bin`, `receipts\patcher-receipt-<32hex>.json` |
| `%LocalAppData%\AntigravityDnsUnlocker\` | `settings.json`, `conflict-user-backup.json`, `pending-<id>.json` (admission до UAC), `last-operation.json`, `last-update-error.log`, `bin\<sha16>\` (staging неэлевированного процесса), `updates\stage-<id>\` (временный staging скачанных обновлений GitHub Releases); отдельно `patcher-pending\patcher-pending-<32hex>.json` для UAC патчера |
| `%ProgramFiles%\Antigravity-Gemini DNS\` | защищённая копия EXE для повышенного автозапуска и `startup.lock` |
| `HKCU\Software\AgDnsTest` | только фикстуры тестов; самотест создаёт и удаляет, gate требует отсутствия перед стартом |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\AntigravityDnsUnlocker` | обычный автозапуск |
| Задача планировщика `Antigravity-Gemini DNS Elevated Logon` | опциональный повышенный автозапуск (highest run level, интерактивная, не SYSTEM) |
| NRPT / DoH / AltHosts | правила `AgDns:<owner>`, регистрации DoH для доменов каталога и (только при явном/каскадном включении запасного режима) маркерный блок `# AGDNS_ALT_HOSTS_BEGIN..END` в `hosts` |

## Доступы

- **Пользователь:** чтение статуса, окно, замер, диагностика, настройки — без прав администратора.
- **Администратор (UAC):** `--enable`/`--restore`/`--resolve-conflicts`/`--rollback-conflicts`, запись патчера в защищённый каталог, установка задачи повышенного автозапуска, запись в `%ProgramData%`.
- **SYSTEM/Administrators:** владельцы защищённого каталога и `operation.lock`; Users — только чтение/выполнение для staged-скриптов.
- **Gate:** одноразовый неэлевированный интерактивный профиль Win11 guest (отдельный SID); см. [BUILD.md](BUILD.md).
- **Внешние сети:** DoH/TLS-проверки провайдеров и опциональная проверка/загрузка обновлений по HTTPS с GitHub Releases (`api.github.com` / `github.com` / `objects.githubusercontent.com`, отключаемо в настройках). Облачные аккаунты и телеметрия не используются.
