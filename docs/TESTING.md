# Тесты и проверки

Офлайн-набор проверяет логику DNS-моста, UI, каталога профилей, механизма обновлений, разрешения конфликтов и патчера с моками и tripwire без изменения системной конфигурации. Реальные UAC/NRPT/DoH-мутации выполняются отдельно на подготовленном стенде с сетевым снимком до и после.

## Уровни проверок

| Уровень | Что проверяет | Инструмент | Нужен админ |
| --- | --- | --- | --- |
| Level 0 (статический) | таблица кодов `Messages.cs` ↔ `src/OWNERSHIP.md`, манифест исходников, правила очистки | `Ownership.Doc.Tests.ps1`, `SourceManifest.Tests.ps1`, `FreezeCleanup.Tests.ps1` | нет |
| Level 1 (`--self-test`) | журнал, staging/ACL, политика, каталог (22 профиля: 10 основных и 12 резервных; 9 стандартных и 13 экспериментальных), UI-геометрия/локализация/text-fit, здоровье, отмена, каналы, патчер, разрешение конфликтов, GitHub Releases updater (SemVer, HTTPS, SHA-256, Zip Slip, PE x64, замена и откат) | тестовый EXE `--self-test` (`OfflineTests*.cs`) | нет |
| Level 2 (контракты, Engine PS, UI, E2E) | `NO_TEST_STAND` скан Release DLL, `--all-contract-tests`, `--conflict-resolution-test`, реестр, реальный `Engine.ps1` под моками и tripwire (`JC-1`), `Tooling.Tests.ps1`, `--ui-smoke`/`--states`/`--ui-surfaces`/`--ui-stress`, E2E тиры 1–15 | `src/tests/`, `src/tools/test.ps1 -Mode STANDARD` | нет |
| Level 3 (protected gate и native) | полный `verify.ps1` в disposable nonadmin desktop, реальный UAC/NRPT/DoH apply & restore, Windows 10/11 | `src/tools/verify.ps1`, [сценарий полевой проверки](NETWORK_COMPATIBILITY_FIELD_TEST.md) | отдельный стенд |
| Level 4 (упаковка и CI) | детерминированная сборка `Release` ×2, portable ZIP + `SHA256SUMS.txt` + source ZIP, сборка из распакованных исходников, CI workflow | `src/app/Package.ps1`, `src/tools/package-source.ps1`, [build.yml](../.github/workflows/build.yml) | нет |

## Режимы единого раннера (`src/tools/test.ps1`)

- `FAST`: `BUILD_TESTS` + `SELF_TEST` + Level 0 (`OWNERSHIP_DOC`, `SOURCE_MANIFEST`, `FREEZE_CLEANUP`). Безопасен для рабочего неадминистративного профиля.
- `STANDARD`: все шаги `FAST` + `BUILD_RELEASE` + `BUILD_RELEASE_DLL` (`NO_TEST_STAND`) + `ALL_CONTRACTS` + `REGISTRY_STAND` + `ENGINE_PS` + `GATE_EVIDENCE` + `GATE_WRAPPER` + `TOOLING_TESTS` + `UI_SMOKE` + `UI_SMOKE_STATES` + `UI_SURFACES` + 10× `UI_SCALE` (RU/EN при 96/120/144/168/192 DPI) + дедуплицированный `E2E_OFFLINE` (`AGDNS_SKIP_UI_STRESS=1`).
- `RELEASE`: запускает `src/tools/verify.ps1 -Tag <Tag>-verify` (включая `EMPTYDIR`, `--ui-stress` и проверку disposable profile), пробрасывает `-NoBuild`, `-DisposableProfileSid`, `-OwnerProfileSid` и опционально `-Publish`.
- `EXTENDED`: `RELEASE` + мутационное тестирование (`python src/tools/mutate.py <MutantSpec>` при переданном `-MutantSpec`, иначе синтаксическая проверка `py_compile`).

## Офлайн-команды

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\src\tools\test.ps1 -Mode FAST
powershell -NoProfile -ExecutionPolicy Bypass -File .\src\tools\test.ps1 -Mode STANDARD
.\src\.work\tests\AntigravityGeminiDns.exe --self-test
.\src\.work\tests\AntigravityGeminiDns.exe --all-contract-tests
.\src\.work\tests\AntigravityGeminiDns.exe --conflict-resolution-test
.\src\.work\tests\AntigravityGeminiDns.exe --ui-surfaces
.\src\.work\tests\AntigravityGeminiDns.exe --ui-smoke out.png --states
.\src\.work\build\AntigravityGeminiDns.exe --verify-scripts
.\src\.work\build\AntigravityGeminiDns.exe --self-test               # ожидается отказ, код 3
.\src\tests\run_engine_ps_tests.ps1 -ScratchRoot <новый-каталог>
```

`--ui-surfaces` по умолчанию использует `MemoryClipboard` (буфер обмена хоста не меняется); тестовые команды могут временно писать в ветку `HKCU\Software\AgDnsTest` и очищают её по завершении. Для `--ui-stress`, инъекции DPI и `RELEASE`/`verify.ps1` используйте отдельный интерактивный неадминистративный профиль. Сетевые команды (`--network`, `--benchmark`, `--doctor`) выполняют read-only проверки в реальной сети.

**Чего нельзя запускать без согласованного стенда и бэкапа сети:** `--enable`, `--restore`, `--resolve-conflicts`, `--integration` (с правами администратора), `--patcher-apply`/`--patcher-restore` по реальным путям без `--patcher-test-root`.

## Моки и tripwire (как читать E2E и `ENGINE_PS`)

`run_engine_ps_tests.ps1` устанавливает tripwire поверх сьютов: любая мутирующая команда DnsClient, Firewall, Task Scheduler или реестра, которую сьют не замокал, бросает исключение вместо обращения к системе. Самопроверка (`TRIPWIRE_SELFCHECK`) подтверждает срабатывание на незамоканном вызове. Если в логе есть строка `TRIPWIRE` или `FAIL`, прогон считается неуспешным.

E2E дополнительно снимает baseline системного состояния до и после (`Initialize-HostSafetyBaseline`): NRPT-правила и DoH-регистрации хоста должны остаться неизменными.

## Где смотреть логи

- `src\.work\logs\<Tag>\` — `test-summary.json`, `build_release.txt`, `build_tests.txt`, `self_test.txt`, `all_contracts.txt`, `e2e.txt`, `engine_ps.txt`, `ui*.txt`, `ui_scale_*.txt`, `release_dll_build.txt`.
- Счётчики процессов и фаз движка: переменная окружения `AGDNS_PERF=<файл>` (см. [INTERFACES.md](INTERFACES.md)).

## Добавление проверок

1. Контрактные и модульные проверки C# — в `src/app/OfflineTests*.cs` (`Check(bool, "описание")`), входят в `--self-test` (`OFFLINE_WIRE_PASS`).
2. Сценарные проверки E2E — в `src/tests/t*.ps1` с регистрацией в `run_offline_e2e_tests.ps1`.
3. Проверки PowerShell-движка — в `src/tests/Engine.*.Tests.ps1` с регистрацией в `run_engine_ps_tests.ps1`.
4. Новые проверки не должны ослаблять существующие инварианты (см. [ARCHITECTURE.md](ARCHITECTURE.md#инварианты) и [OWNERSHIP.md](../src/OWNERSHIP.md)).
