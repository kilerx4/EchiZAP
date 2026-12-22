**macOS 13+** · RU / EN · **avgrain**

[⬇ Apple Silicon · M1 и новее](https://github.com/kilerx4/EchiZAP/releases/download/mac-v2.2.0/EchiZAP-osx-arm64.dmg) · [⬇ Intel](https://github.com/kilerx4/EchiZAP/releases/download/mac-v2.2.0/EchiZAP-osx-x64.dmg)

## EchiZAP впервые на Mac

Открой DMG, перенеси EchiZAP в «Программы» и запусти оттуда. Если не знаешь, какой файл нужен, загляни в меню  → «Об этом Mac». Для чипа Apple выбирай **arm64**, для процессора Intel — **x64**.

- **Telegram Desktop.** Нажми «Подключить» и подтверди адрес 127.0.0.1. Резерв от @ProxyMTProto можно включить отдельно. Сторонние прокси видят IP и время соединения.
- **Discord и YouTube.** Десять профилей HTTPS и автоподбор для каждого сервиса. Полностью закрой Discord через ⌘Q и открой из EchiZAP. Для YouTube нужен Chrome, Brave, Edge или Chromium. Используется отдельный профиль браузера.
- **Диагностика.** Нажми «Сохранить логи» и отправь ZIP с рабочего стола **avgrain**. Внутри события за последние 24 часа. Автоматической отправки нет.

**Сборка и проверки.** Обе архитектуры прошли [нативные тесты](https://github.com/kilerx4/EchiZAP/actions/runs/51116277833) из одного коммита. Итоговые образы упакованы на Intel Mac. Версия arm64 собрана кросс-компиляцией.

**Ограничения предварительной версии.** Голосовой UDP Discord остаётся прямым. Доступность зависит от провайдера. Сворачивай окно, чтобы оставить прокси включённым. У приложения локальная подпись без нотариального заверения Apple. [Инструкция](https://github.com/kilerx4/EchiZAP/blob/main/README.ru.md) · [Проверки](https://github.com/kilerx4/EchiZAP/blob/main/TESTS.md)

---

## English · First Mac preview

Choose **arm64** for Apple Silicon or **x64** for Intel. Open the DMG, drag EchiZAP to Applications and start it from there. The app is ad-hoc signed without Apple notarization.

- Connect Telegram Desktop once and confirm 127.0.0.1. The optional public fallback is off by default. Proxy operators can see your IP and connection times.
- Quit Discord with Command-Q before opening it from the dashboard. YouTube runs in a separate Chrome, Brave, Edge or Chromium profile. The app selects from ten HTTPS profiles independently for each service. Discord voice UDP remains direct.
- Choose **Save logs** and send the desktop ZIP to **avgrain** if needed. No automatic uploads.

Both architectures passed [native tests](https://github.com/kilerx4/EchiZAP/actions/runs/51116277833) at the release commit. The final images were packaged on Intel with a cross-build for arm64.

Keep the app open or minimized. Results vary by network. [English guide](https://github.com/kilerx4/EchiZAP#macos) · [Test results](https://github.com/kilerx4/EchiZAP/blob/main/TESTS.md)
