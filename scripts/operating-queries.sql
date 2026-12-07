-- Use an approved read identity against the selected environment. No credentials here.
SELECT status,count(*) AS orders FROM orders.purchases GROUP BY status ORDER BY status;

-- This is current outstanding state, not a complete historical status-event log.
SELECT id,status,version,created_at,updated_at,
       CURRENT_TIMESTAMP-created_at AS age
FROM orders.purchases
WHERE status IN ('Submitted','Accepted')
ORDER BY created_at LIMIT 20;

-- Distinct durable purchases, unlike a count of successful HTTP retry responses.
SELECT date_trunc('hour',created_at) AS hour,count(*) AS recorded_purchases
FROM orders.purchases
GROUP BY date_trunc('hour',created_at) ORDER BY hour DESC LIMIT 24;
