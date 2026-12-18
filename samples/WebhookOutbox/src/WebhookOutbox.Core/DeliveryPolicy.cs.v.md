# WebhookOutbox/DeliveryPolicy

Classifies an HTTP response for outbox delivery. Success and permanent client errors are final. Other responses remain pending. HTTP 408, 425, and 429 are retryable.

## Permissions
- Only: `pure`

## Behavior

### `Classify(status: int) -> DeliveryDisposition`

- When `200 <= status < 300`, returns `result == DeliveryDisposition.Delivered`
- When `400 <= status < 500 and status != 408 and status != 425 and status != 429`, returns `result == DeliveryDisposition.Rejected`
- When `status < 200 or 300 <= status < 400 or status == 408 or status == 425 or status == 429 or status >= 500`, returns `result == DeliveryDisposition.Retry`

| status | returns |
| --- | --- |
| 199 | Retry |
| 200 | Delivered |
| 299 | Delivered |
| 300 | Retry |
| 400 | Rejected |
| 408 | Retry |
| 425 | Retry |
| 429 | Retry |
| 499 | Rejected |
| 500 | Retry |
