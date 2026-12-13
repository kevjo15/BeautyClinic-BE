using Domain_Layer.Models;

namespace Application_Layer.Interfaces;

public interface IConversationAccessService
{
    Task<ConversationModel?> GetForUserAsync(
        Guid conversationId,
        string userId,
        bool allowAll = false);

    Task<List<ConversationModel>> GetAllForUserAsync(
        string userId,
        bool allowAll = false);
}
