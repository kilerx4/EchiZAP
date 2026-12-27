# EchiZAP · История обновлений / Release notes

**avgrain** · [Русская инструкция](README.ru.md) · [English guide](README.md)

## 2.8.4 · Windows

[Windows x64 EXE](https://github.com/kilerx4/EchiZAP/releases/download/v2.8.4/EchiZAP.exe) · [Изменения и ограничения · Changes and limitations](releases/v2.8.4.md) · [Проверки · Tests](TESTS.md)

* **YouTube** сравнивает два запасных профиля после повторных коротких передач с одного сервера. Новые данные отменяют сравнение. Для повторного сбоя есть следующая пара.
* **Discord** учитывает подтверждённые повторы UDP при смене каналов. Прерванная попытка не ухудшает рейтинг. Стрим учитывается отдельно.
* **Журнал** сохраняет до 1 МиБ за час, отдаёт приоритет событиям звонка и показывает причины потери записей. В ZIP можно сопоставить выбор временного профиля с передачей данных.
* **Обновление** доступно через встроенную проверку обновлений EchiZAP.

YouTube Auto now tests two alternatives after repeated short transfers to the same server. Progress cancels the comparison. Discord can prepare another UDP profile after a confirmed sequence of retries without penalizing a cancelled join. The support ZIP separates RTC attempts and media trials and reports missing records. Windows users can upgrade in the app.

## 2.8.3 · Windows · предварительный выпуск / preview

[Windows x64 EXE](https://github.com/kilerx4/EchiZAP/releases/download/v2.8.3/EchiZAP.exe) · [Изменения и ограничения · Changes and limitations](releases/v2.8.3.md)

YouTube в открытых вкладках Яндекса, быстрая смена каналов Discord и раздельная проверка медиа Telegram.

YouTube recovery in Yandex tabs, Discord channel switching and independent Telegram media checks.

## 2.8.1 · Windows

[2.8.1 · RU / EN](releases/v2.8.1.md) — Discord UDP, YouTube, Yandex Browser.

## 2.8.0 · Windows

[Скачать / Download](https://github.com/kilerx4/EchiZAP/releases/download/v2.8.1/EchiZAP.exe) · [Подробности / Details](releases/v2.8.0.md)

Исправлен пропуск видеосерверов YouTube у провайдеров. Автоподбор учитывает ответ самого видеосервера. Обновлено главное окно. Встроенный портрет показывается целиком по высоте. Пользовательские фото сохраняются.

Windows now includes verified provider-hosted YouTube caches and ranks profiles using media server checks. The redesigned window shows the full-height default portrait and keeps existing custom photos.

## 2.7.0 · Windows

[Скачать / Download](https://github.com/kilerx4/EchiZAP/releases/download/v2.7.0/EchiZAP.exe) · [Подробности / Details](releases/v2.7.0.md)

- Автоподбор Discord проверяет страницу, весь основной скрипт, API и подтверждение шлюза. Быстрый ответ не скрывает обрыв загрузки. Рейтинг сначала учитывает стабильность.
- Discord Auto verifies the page, entire main script, API and gateway heartbeat. Light checks cannot mask a failed download. Confirmed reliability takes priority over speed.

## 2.6.1 · Windows

[Скачать / Download](https://github.com/kilerx4/EchiZAP/releases/download/v2.6.1/EchiZAP.exe) · [Подробности / Details](releases/v2.6.1.md)

- Кнопка «Запустить Discord» подбирает адреса для одного запуска. Проверка загрузки окна учитывает обрывы после HTTP 200 и зависание на Starting. Рейтинг Discord обновляется с профиля № 23.
- При обнаружении VPN Zapret2 и локальный прокси Telegram встают на паузу. Возобновление после восьми секунд стабильного прямого маршрута.
- Launch Discord tests page, script and gateway addresses for one launch. Auto mode checks for incomplete downloads, tracks delayed startup and resets the Discord ranking to start with profile 23.
- VPN routes pause Zapret2 and the Telegram relay until direct routing has been stable for eight seconds.

## 2.6.0 · Windows + macOS

[Windows](releases/v2.6.0.md) · [macOS](releases/mac-v2.6.0.md)

Нажмите на портрет, чтобы выбрать фотографию, настроить кадр и сохранить её на компьютере. Исходный портрет Ехидны можно вернуть в любой момент.

Click the portrait to choose a photo, adjust the crop and save it locally. Restore the original Echidna portrait at any time.

## 2.5.0 · Windows

[Описание и загрузка / Release notes and download](releases/v2.5.0.md)

В настройках появился экспериментальный запуск Antigravity на один сеанс напрямую через провайдера. Выключен по умолчанию. Доступ к Gemini не подтверждён.

Settings now offers an experimental, one-session Antigravity launcher using your ISP connection. Off by default. Gemini access is unverified.

## 2.4.0 · macOS

[Описание и загрузка / Release notes and download](releases/mac-v2.4.0.md)

Запасные IPv4 для Discord и YouTube, ручное обновление резерва Telegram и сброс устаревших результатов при сбое.

Alternate IPv4 addresses for Discord and YouTube, manual Telegram fallback refresh and stale result cleanup on failure.

## 2.4.1 · Windows

[Описание и загрузка / Release notes and download](releases/v2.4.1.md) · [Проверки / Tests](TESTS.md)

Исправлена проверка Discord и YouTube при запуске копий с номером в имени. Счётчик учитывает только подтверждённые профили. Логи показывают, на каком этапе остановилось подключение.

Discord and YouTube probes now recognize numbered downloads. The counter shows only profiles confirmed by the engine. Support logs include connection stages.

## 2.4.0 · Windows

[Скачать и прочитать изменения / Download and release notes](releases/v2.4.0.md) · [Проверки / Tests](TESTS.md)

В настройках появился защищённый DNS с автоматическим выбором сервера по задержке. Настройки Windows и браузера сохраняются. Резерв Telegram включается отдельно.

Settings now show the selected DNS over HTTPS provider and latency. EchiZAP automatically retries through other encrypted resolvers. Public Telegram proxies remain opt-in.

## 2.3.1 · Windows

[Скачать и прочитать изменения / Download and release notes](releases/v2.3.1.md) · [Проверки / Tests](TESTS.md)

В фильтре YouTube крупные диапазоны Google заменены точными адресами DNS. Обычный браузер работает без расширений. При совпадении IP остаётся проверка имени сервера.

The YouTube filter uses exact DNS addresses. The regular browser needs no extension. Shared addresses still require a matching hostname.

## 2.3.0 · Windows and macOS Preview

[Windows](releases/v2.3.0.md) · [macOS](releases/mac-v2.3.0.md) · [Tests](TESTS.md)

Добавили проверку GitHub при запуске и каждые шесть часов, установку по кнопке, отмену загрузки и откат при сбое запуска. Windows ограничивает обработку выбранным сетевым интерфейсом и проверяет домен перед применением веб-профиля. На Mac у Discord и YouTube разные правила PAC. В автоподборе YouTube добавилась проверка API.

Added six-hour GitHub checks, one-click updates, download cancellation and rollback on startup failure. Windows restricts filtering to the selected adapter and checks hostnames before applying web profiles. Mac uses separate PAC rules for Discord and YouTube. YouTube scoring includes its API host.

## 2.2.1 · Windows

[Что нового / Full notes](releases/v2.2.1.md) · [Download](https://github.com/kilerx4/EchiZAP/releases/tag/v2.2.1)

Исправили задержки при открытии Авито и других сайтов. Драйвер проверяет сети включённых сервисов до перехвата. Добавили 798 проверок фильтра.

Fixed connection delays on unrelated sites. The driver now checks the selected services’ destination networks before interception. Added 798 packet checks.

## 2.2.0 · Windows

[Что нового / Full notes](releases/v2.2.0.md) · [Download](https://github.com/kilerx4/EchiZAP/releases/tag/v2.2.0)

- Журнал за сутки и ZIP на рабочем столе одной кнопкой.
- Резерв Telegram из @ProxyMTProto с проверкой ответов и удалением нерабочих адресов.
- Меньше повторных проверок нестабильных маршрутов при хорошем основном соединении.

One-click diagnostic ZIP, opt-in Telegram fallback with verified replies and automatic cleanup, and fewer retries on failing routes.

## 2.2.0 · macOS Preview

[Что нового / Full notes](releases/mac-v2.2.0.md) · [Download](https://github.com/kilerx4/EchiZAP/releases/tag/mac-v2.2.0)

Первая сборка для Apple Silicon и Intel. Локальный прокси Telegram, десять профилей HTTPS и экспорт логов. Голосовой UDP Discord идёт напрямую.

First Apple Silicon and Intel builds. Telegram relay, ten HTTPS profiles and log export. Discord voice UDP stays direct.

## 2.1.0 · Windows

[Release](https://github.com/kilerx4/EchiZAP/releases/tag/v2.1.0)

Настройки, запуск при входе в Windows и интерфейс на русском и английском языках.

Settings, Windows sign-in startup and a bilingual desktop interface.
