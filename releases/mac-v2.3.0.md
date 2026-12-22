[**Apple Silicon · arm64**](https://github.com/kilerx4/EchiZAP/releases/download/mac-v2.3.0/EchiZAP-osx-arm64.dmg) · [**Intel · x64**](https://github.com/kilerx4/EchiZAP/releases/download/mac-v2.3.0/EchiZAP-osx-x64.dmg) · [Русская инструкция](https://github.com/kilerx4/EchiZAP/blob/mac-v2.3.0/README.ru.md) · [English guide](https://github.com/kilerx4/EchiZAP/blob/mac-v2.3.0/README.md)

## macOS 13+ · Предварительная версия

1. Выберите DMG для своего Mac. Закройте предыдущую версию и перенесите EchiZAP в «Программы» или ~/Applications. Не запускайте обновление внутри образа диска.
2. Теперь EchiZAP проверяет GitHub при запуске и каждые шесть часов. Следующий релиз можно установить кнопкой **«Обновить до …»**. Проверяются SHA-256, идентификатор, версия и локальная подпись приложения. Если запуск не удался, программа пытается вернуть старый пакет.
3. Для Discord и YouTube действуют раздельные правила браузера. Прокси сверяет домен в CONNECT с именем сервера в TLS до подключения к сайту. Проверка YouTube теперь охватывает API и Googlevideo.

Голосовой UDP Discord на Mac идёт напрямую. Локальная подпись ad hoc, без нотариального заверения Apple. Для обновления нужна запись в папку приложения. Перед перезапуском завершите звонки.

## English · macOS preview

1. Pick your Mac's DMG above. Quit the old version and drag EchiZAP to Applications or ~/Applications. Launch the installed copy.
2. GitHub checks run at launch and every six hours. Use **Update to …** to download the next version and restart. The app verifies the digest, bundle identifier, version and ad-hoc signature. A failed launch check triggers rollback.
3. Discord and YouTube now use separate PAC rules. The relay checks that the CONNECT host and TLS server name agree before opening an upstream connection. YouTube tests also cover the API and Googlevideo.

Voice UDP stays direct on Mac. This build uses ad-hoc signing and has no Apple notarization. Updates require a writable application folder. Finish active calls before updating.

Maintained by **avgrain**
