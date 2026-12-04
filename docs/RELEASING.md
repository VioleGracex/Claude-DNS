# Подготовка и публикация релиза

Этот документ описывает инженерный регламент сборки, проверки и ручной публикации бинарного выпуска **Antigravity-Gemini DNS (AGDNS)**.

## 1. Сборка и офлайн-гейт

Все проверки выполняются из корня чистого дерева исходников в Windows PowerShell 5.1 с .NET SDK, зафиксированным в [`global.json`](../global.json):

```powershell
# Полный стандартный офлайн-гейт (27 шагов, неадминистративный профиль)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\tools\test.ps1 -Mode STANDARD -Tag release-check

# Детерминированная Release-сборка (win-x64, self-contained, single-file, PublishTrimmed=false)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\app\Build.ps1
```

Проверка детерминизма выполняется сборкой из двух разных каталогов (включая распакованный source archive) с одинаковой версией SDK/runtime packs и сверкой `Get-FileHash -Algorithm SHA256`.

Дополнительно на итоговом Release EXE подтверждается:
- `--version` совпадает с `<Version>` в `src/app/AntigravityGeminiDns.csproj`;
- `--verify-scripts` возвращает `"Verified": true`;
- тестовый стенд и экспериментальный брокер исключены (`--self-test` и `--broker-status` завершаются с кодом `3`: `TEST_STAND_NOT_IN_RELEASE` / `BROKER_NOT_IN_RELEASE`);
- архитектура PE32+ x64 (`WinExe`).

Для защищённого финального gate (`-Mode RELEASE`) используется изолированный неадминистративный профиль Windows (`src/tools/verify.ps1`); нативная UAC-приёмка (реальное подключение, разрешение конфликтов, откат и проверка целевых клиентов) выполняется отдельно по [сценарию полевой проверки](NETWORK_COMPATIBILITY_FIELD_TEST.md).

## 2. Упаковка релизных артефактов

```powershell
# Портативный ZIP (AntigravityGeminiDns-<ver>-win-x64.zip + LICENSE + docs/licenses/*) и SHA256SUMS.txt
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\app\Package.ps1 `
  -ExePath .\src\.work\build\AntigravityGeminiDns.exe `
  -OutputDirectory .\dist `
  -ReadmePath .\README.md

# Чистый архив исходного кода (без .git, bin/obj/.work, бинарников и внутренних отчётов)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\tools\package-source.ps1 `
  -OutputPath .\dist\AntigravityGeminiDns-<ver>-src.zip
```

Контрольные суммы всех публикуемых файлов фиксируются в едином `SHA256SUMS.txt` (используется пользователями для ручной проверки и встроенным updater `1.2.0+` при обновлении на `1.2.1+`).

## 3. Роль CI и ручная публикация GitHub Release

- Рабочий процесс [`.github/workflows/build.yml`](../.github/workflows/build.yml) (синхронизирован с [`src/tools/ci/build.yml`](../src/tools/ci/build.yml)) при обычном `push` в `main` запускает сборку, неадминистративный `test.ps1 -Mode STANDARD` через `Invoke-NonElevated.ps1`, упаковку ZIP и загрузку workflow-артефакта. **Обычный `push` в ветку никогда не создаёт теги и не публикует GitHub Release.**
- Создание черновика (`draft: true`) в `build.yml` выполняется **только** при явной отправке релизного тега `v*` после сверки тега с `<Version>` в `.csproj`.
- Публикация тега `v*`, проверка загруженных артефактов (`AntigravityGeminiDns-<ver>-win-x64.zip`, при необходимости `AntigravityGeminiDns.exe`, `AntigravityGeminiDns-<ver>-src.zip`, `SHA256SUMS.txt`) и перевод черновика в опубликованный Release всегда выполняются владельцем вручную.
- Без коммерческого сертификата подписи кода исполняемый файл остаётся неподписанным (`unsigned`); фиктивные или самоподписанные сертификаты не применяются.

## 4. Совместимость обновлений между релизами

- Переход `1.1.0 → 1.2.0` выполняется пользователями вручную (`1.1.0` не содержала встроенного updater).
- Начиная с `1.2.0`, встроенный `UpdateChecker` ожидает на GitHub Releases архив `AntigravityGeminiDns-<ver>-win-x64.zip` (либо `AntigravityGeminiDns.exe`) и файл `SHA256SUMS.txt` (или `digest` в ответе GitHub Releases API).
