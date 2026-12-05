#!/bin/bash
# Proof of Concept: прозрачная маршрутизация через Xray TUN внутри network namespace.
# Основной namespace сервера не изменяется.
set -u

NS=harpoc
VH=hhpoc
VN=hnpoc
GW=10.201.99.1
NIP=10.201.99.2
XRAY=/opt/honest-approuter/xray/xray
HAR=/usr/bin/har
SOCKS_PORT=10805     # Нидерланды

echo "=== 0. очистка предыдущего запуска (по точным именам) ==="
ip netns del $NS 2>/dev/null
ip link del $VH 2>/dev/null

echo "=== 1. внешний IP сервера ==="
curl -s -m 10 https://api.ipify.org; echo " ← хост"

echo "=== 2. существующий SOCKS5 Нидерландов ==="
curl -s -m 20 --socks5-hostname 127.0.0.1:$SOCKS_PORT https://api.ipify.org; echo " ← через NL socks"

echo "=== 3. создание namespace и veth ==="
ip netns add $NS || exit 1
ip link add $VH type veth peer name $VN || exit 1
ip link set $VN netns $NS
ip addr add $GW/30 dev $VH
ip link set $VH up
ip netns exec $NS ip addr add $NIP/30 dev $VN
ip netns exec $NS ip link set $VN up
ip netns exec $NS ip link set lo up

echo "=== 4. ограниченный relay на veth (только SOCKS и DNS) ==="
nohup $HAR __forward --listen $GW:19000 --target 127.0.0.1:$SOCKS_PORT >/tmp/poc-fwd.log 2>&1 &
FWD_PID=$!
nohup $HAR __dns --listen $GW:53 --relay $GW:19000 --resolver 1.1.1.1:53 >/tmp/poc-dns.log 2>&1 &
DNS_PID=$!

echo "=== 5. DNS namespace через штатный механизм /etc/netns ==="
mkdir -p /etc/netns/$NS
echo "nameserver $GW" > /etc/netns/$NS/resolv.conf

echo "=== 6. конфигурация Xray TUN (inbound tun → outbound socks) ==="
cat > /tmp/poc-xray.json <<'JSON'
{
  "log": { "loglevel": "warning" },
  "inbounds": [
    {
      "tag": "tun-in",
      "protocol": "tun",
      "settings": {
        "name": "har0",
        "mtu": 1500,
        "gateway": ["10.77.0.1/16"]
      },
      "sniffing": { "enabled": true, "destOverride": ["http", "tls", "quic"] }
    }
  ],
  "outbounds": [
    {
      "tag": "via-socks",
      "protocol": "socks",
      "settings": { "servers": [ { "address": "10.201.99.1", "port": 19000 } ] }
    }
  ]
}
JSON

$XRAY run -test -c /tmp/poc-xray.json >/tmp/poc-test.log 2>&1 || { echo "конфиг TUN отклонён:"; tail -3 /tmp/poc-test.log; exit 1; }
echo "конфиг TUN принят"

# Маршрут до relay: более специфичный, чем default, поэтому трафик самого Xray не уходит в TUN.
ip netns exec $NS ip route add $GW/32 dev $VN

echo "=== 7. запуск TUN backend внутри namespace ==="
nohup ip netns exec $NS $XRAY run -c /tmp/poc-xray.json >/tmp/poc-xray.log 2>&1 &
XRAY_PID=$!
sleep 5

echo "--- tun устройство ---"
ip netns exec $NS ip -br addr show har0 2>/dev/null || echo "har0 отсутствует"
# Xray не добавляет маршрут автоматически: направляем весь трафик в TUN.
# Более специфичные маршруты (/30 и /32 до relay) остаются через veth.
ip netns exec $NS ip route add default dev har0 2>/dev/null
echo "--- маршруты в namespace ---"
ip netns exec $NS ip route
echo "--- лог xray ---"
tail -4 /tmp/poc-xray.log

echo "=== 8. ТЕСТ: приложение БЕЗ прокси-переменных (env -i) ==="
ip netns exec $NS env -i /usr/bin/curl -s -m 25 https://api.ipify.org; echo " ← из namespace"
echo "--- DNS внутри namespace ---"
ip netns exec $NS env -i /usr/bin/getent hosts api.ipify.org || echo "DNS не разрешился"

echo "=== 9. FAIL-CLOSED: останавливаем TUN backend ==="
kill $XRAY_PID 2>/dev/null
sleep 2
ip netns exec $NS env -i /usr/bin/curl -s -m 8 https://api.ipify.org; RC=$?
echo "код curl=$RC (ненулевой = прямого доступа нет)"

echo "=== 10. очистка ==="
kill $FWD_PID $DNS_PID 2>/dev/null
ip netns del $NS 2>/dev/null
ip link del $VH 2>/dev/null
echo "netns: $(ip netns list | wc -l), veth: $(ip -br link | grep -cE '^hh|^hn')"
echo "=== 11. сервер после PoC ==="
systemctl is-active honest-approuter docker ssh
curl -s -m 10 https://api.ipify.org; echo " ← хост по-прежнему"
