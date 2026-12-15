# Memory and probe capture rules

Commit utilization and paging reads are optional built-in rules. They use the counters already recorded with each resource sample and follow the existing threshold, duration, cooldown and hysteresis behavior. Commit is a percentage of the commit limit. Paging reads count disk read operations that resolve hard faults per second.

Probe rules use the existing scoped rule editor. A rule identifies a configured probe target by hostname or IP address and a consecutive probe count. Only observations for that target advance its state. Latency counts successful replies over the threshold. Timeouts require consecutive timed-out attempts. An unavailable observation, a break in desktop sampling, or more than 20 seconds between observations for the target clears the streak. Recovery requires the configured count of below-threshold replies or successful replies for the timeout rule. Cooldown is independent for each rule.

## Result

The new rules are off by default. Reports preserve the trigger measurement and describe process readings as context. Saved incidents select the existing Memory or Network timeline and retain the trigger metric. Probe incidents store the target and a dedicated probe count. The desktop reuses the existing probe sampler and does not start extra network requests for capture rules.
