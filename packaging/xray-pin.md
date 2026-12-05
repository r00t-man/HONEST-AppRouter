# Закреплённый движок Xray для Linux-пакета

Пакет `honest-approuter` содержит Xray, чтобы чистая установка сразу
поддерживала VLESS. Бинарник берётся не из latest, а из проверенного артефакта.

| Параметр | Значение |
|---|---|
| Версия | Xray 26.11.9 (**26.11.9**, commit `676eaf6`, go1.27.3, linux/amd64) |
| Источник | собственный пакет `honest-approuter_0.2.0-alpha_amd64.deb` |
| sha256 пакета-источника | `cbe2c70262f52305fc601fb0862afae8f47cc37c0f40576c7f360e782d176692` |
| sha256 бинарника `xray` | `e87bce586acdb9136aa5b1f1d9c8db9f1ea1d145b6d86368c7f6f662f9f6a66d` |
| Проверка при сборке | `packaging/build-deb.sh` сверяет sha256 и падает при несовпадении |

## Как получить артефакт

```bash
dpkg-deb -x honest-approuter_0.2.0-alpha_amd64.deb /tmp/xray-src
XRAY_DIR=/tmp/xray-src/opt/honest-approuter/xray \
XRAY_SHA256=e87bce586acdb9136aa5b1f1d9c8db9f1ea1d145b6d86368c7f6f662f9f6a66d \
  bash packaging/build-deb.sh out/
```

Если проверяемого артефакта нет — пакет собирать без движка нельзя молча:
скрипт печатает предупреждение, а установка без xray не даст VLESS.

## Почему это важно

Пакеты 0.1.0/0.2.0 содержали xray внутри и имели `postrm: rm -rf /opt/honest-approuter`,
то есть удаляли всё дерево, включая компоненты, которыми не владеют. В 0.3.0 движок
снова входит в пакет, а `postrm` больше не удаляет пользовательские данные и
AWG-модуль (только при `purge` с `HONEST_PURGE_DATA=1`).