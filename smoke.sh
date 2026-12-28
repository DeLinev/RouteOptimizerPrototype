#!/bin/sh
# Виконується всередині web на окремому стенді. Cookie залишається в контейнері до читання.
set -eu
umask 077
url=http://127.0.0.1/api
jar=/tmp/release-cookie
test "$(curl -fsS "$url/health")" = Healthy
post() {
  curl -fsS -H 'Content-Type: application/json' -d "$2" "$url/$1" -c "$jar" >/dev/null
}
case "$1" in
  write)
    key=$(cat /proc/sys/kernel/random/uuid)
    secret=$(cat /proc/sys/kernel/random/uuid)
    user="{\"email\":\"$key@example.test\",\"password\":\"$secret\""
    post register "$user,\"company\":\"Check\",\"name\":\"Operator\",\"address\":\"Kyiv\",\"latitude\":50,\"longitude\":30}"
    post login "$user}"
    depot=$(curl -fsS -b "$jar" "$url/admin/fleet" | sed -n 's/.*"depots":\[{"id":\([0-9]*\).*/\1/p')
    test -n "$depot"
    car="{\"depotId\":$depot,\"plate\":\"KA 7324 AA\",\"make\":\"Ford\",\"model\":\"Transit\",\"payload\":500,\"volume\":5,\"category\":\"B\",\"status\":\"Active\"}"
    curl -fsS -b "$jar" -H 'Content-Type: application/json' -d "$car" "$url/admin/vehicles" >/dev/null
    echo 'Nginx: registered, logged in, created vehicle'
    ;;
  read)
    trap 'rm -f "$jar"' EXIT
    saved=$(curl -fsS -b "$jar" "$url/admin/fleet")
    echo "$saved" | grep -q '"plate":"KA 7324 AA"'
    echo 'Nginx: session and vehicle persisted after API restart'
    ;;
  *) exit 2 ;;
esac
exit 0
