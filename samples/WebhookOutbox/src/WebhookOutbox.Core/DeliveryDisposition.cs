namespace WebhookOutbox.Core;

public enum DeliveryDisposition
{
    Retry,
    Delivered,
    Rejected,
}
