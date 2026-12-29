#!/bin/bash
# The public IPv4 address and the local ones as ThixFred results (JSON); Enter copies.
items=()
public=$(curl -s --max-time 4 https://api.ipify.org)
if [ -n "$public" ]; then items+=("{\"title\":\"$public\",\"subtitle\":\"Öffentlich (api.ipify.org)\",\"arg\":\"$public\"}"); fi
while read -r _ interface _ address _; do
  address=${address%%/*}
  if [ -n "$address" ]; then items+=("{\"title\":\"$address\",\"subtitle\":\"Lokal · $interface\",\"arg\":\"$address\"}"); fi
done < <(ip -4 -o address show scope global 2>/dev/null)
(IFS=,; echo "{\"items\":[${items[*]}]}")
