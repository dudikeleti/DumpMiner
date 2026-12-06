#!/bin/bash
pid=$1; dump=$2
echo "== hook pid=$pid dump=$dump"
python3 .github/probe/regions.py $pid "${dump%.dmp}.regions.json"
vmmap --summary $pid 2>/dev/null | sed -n '/^Writable regions/p;/^REGION TYPE/,/^TOTAL, minus/p'
