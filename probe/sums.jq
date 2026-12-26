def of(c): [c | select(.trap | not)];
(.cases[] | select((.crashes | length) > 0) | (of(.crashes[]) as $c | [.case, ($c | length), ([$c[] | select(.verdict == "right")] | length), ([$c[] | select(.verdict == "wrong")] | length), ([$c[] | select(.originFound)] | length)] | @tsv)),
(.rules[] | tojson | .[0:400]), (.faultingValues | tojson | .[0:1500])
