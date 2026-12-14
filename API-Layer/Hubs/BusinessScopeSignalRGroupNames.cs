using Application_Layer.Common;

namespace API_Layer.Hubs;

public static class BusinessScopeSignalRGroupNames
{
    public static string Conversation(ResolvedBusinessScope scope, Guid conversationId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return Conversation(scope.TenantId, scope.OrganizationId, conversationId);
    }

    public static string Conversation(Guid tenantId, Guid organizationId, Guid conversationId)
    {
        EnsureScope(tenantId, organizationId);
        if (conversationId == Guid.Empty)
        {
            throw new ArgumentException("Conversation ID is required.", nameof(conversationId));
        }

        return $"tenant:{tenantId:D}:org:{organizationId:D}:conversation:{conversationId:D}";
    }

    public static string ConversationParticipant(ResolvedBusinessScope scope, Guid conversationId, string userId)
    {
        if (!Guid.TryParse(userId, out var participant) || participant == Guid.Empty)
            throw new ArgumentException("Participant ID is required.", nameof(userId));
        return $"{Conversation(scope, conversationId)}:participant:{participant:D}";
    }

    public static string User(ResolvedBusinessScope scope, string userId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return User(scope.TenantId, scope.OrganizationId, userId);
    }

    public static string User(NotificationDeliveryScope scope, string userId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return User(scope.TenantId, scope.OrganizationId, userId);
    }

    public static string User(Guid tenantId, Guid organizationId, string userId)
    {
        EnsureScope(tenantId, organizationId);
        if (string.IsNullOrWhiteSpace(userId))
        {
            throw new ArgumentException("User ID is required.", nameof(userId));
        }

        return $"tenant:{tenantId:D}:org:{organizationId:D}:user:{userId.Trim()}";
    }

    private static void EnsureScope(Guid tenantId, Guid organizationId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant ID is required.", nameof(tenantId));
        }

        if (organizationId == Guid.Empty)
        {
            throw new ArgumentException("Organization ID is required.", nameof(organizationId));
        }
    }
}
