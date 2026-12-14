using Application_Layer.Interfaces;
using Domain_Layer.Models;

namespace Application_Layer.Common;

public sealed class ConversationAccessService : IConversationAccessService
{
    private readonly IConversationRepository _conversationRepository;

    public ConversationAccessService(IConversationRepository conversationRepository)
    {
        _conversationRepository = conversationRepository;
    }

    public async Task<ConversationModel?> GetForUserAsync(
        Guid conversationId,
        string userId,
        bool allowAll = false)
    {
        if (!Guid.TryParse(userId, out var participantId))
        {
            return null;
        }

        var conversation = await _conversationRepository.GetByIdAsync(conversationId);
        if (conversation == null)
        {
            return null;
        }

        return allowAll || conversation.ParticipantIds.Contains(participantId)
            ? conversation
            : null;
    }

    public async Task<List<ConversationModel>> GetAllForUserAsync(
        string userId,
        bool allowAll = false)
    {
        if (!Guid.TryParse(userId, out var participantId))
        {
            return [];
        }

        var conversations = await _conversationRepository.GetAllAsync();
        return allowAll
            ? conversations
            : conversations.Where(c => c.ParticipantIds.Contains(participantId)).ToList();
    }
}
