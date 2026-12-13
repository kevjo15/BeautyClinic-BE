namespace Domain_Layer.Models;

public class NotificationModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrganizationId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public bool IsRead { get; set; }
    public NotificationType Type { get; set; }
    public string UserId { get; set; } = string.Empty;
    public UserModel? User { get; set; }
    public Guid? BookingId { get; set; }
    public BookingModel? Booking { get; set; }
    public Guid? ConversationId { get; set; }
}


public enum NotificationType
{
    BookingReminder,
    BookingConfirmation,
    BookingCancellation,
    BookingUpdated,
    MessageReceived,
    NoShowFeeCharged,
    PaymentFailed
}
