using Application_Layer.Interfaces;
using Domain_Layer.Models;
using Infrastructure_Layer.Database;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Repositories.Conversation
{
    public class ConversationRepository : IConversationRepository
    {
        private readonly ElsaBeautyDbContext _context;
        private readonly IBusinessScopeAccessor _scopeAccessor;

        public ConversationRepository(
            ElsaBeautyDbContext context,
            IBusinessScopeAccessor scopeAccessor)
        {
            _context = context;
            _scopeAccessor = scopeAccessor;
        }

        public async Task<ConversationModel?> GetByIdAsync(Guid id)
        {
            return await ScopedConversations().Include(c => c.Messages)
                .FirstOrDefaultAsync(x => x.Id == id);
        }

        public async Task CreateAsync(ConversationModel conversation)
        {
            var scope = _scopeAccessor.Current;
            conversation.TenantId = scope.TenantId;
            conversation.OrganizationId = scope.OrganizationId;
            _context.Conversations.Add(conversation);
            await _context.SaveChangesAsync();
        }

        public async Task UpdateAsync(ConversationModel conversation)
        {
            EnsureCurrentScope(conversation);
            // Every mutation loads the conversation first. Keep EF's property
            // diff: a read receipt/LastMessageAt must never write an old
            // participant snapshot over a concurrent staff reassignment.
            if (_context.Entry(conversation).State == EntityState.Detached)
                throw new InvalidOperationException("Load the conversation before updating it.");
            _context.Entry(conversation).Property(item => item.TenantId).IsModified = false;
            _context.Entry(conversation).Property(item => item.OrganizationId).IsModified = false;
            await _context.SaveChangesAsync();
        }

        public async Task<List<MessageModel>> GetMessagesAsync(Guid conversationId)
        {
            var scope = _scopeAccessor.Current;
            return await _context.Messages
                .Where(message => message.ConversationId == conversationId &&
                    _context.Conversations.Any(conversation =>
                        conversation.Id == message.ConversationId &&
                        conversation.TenantId == scope.TenantId &&
                        conversation.OrganizationId == scope.OrganizationId))
                .ToListAsync();
        }
        
        public async Task<List<ConversationModel>> GetAllAsync()
        {
            return await ScopedConversations().ToListAsync();
        }

        private IQueryable<ConversationModel> ScopedConversations()
        {
            var scope = _scopeAccessor.Current;
            return _context.Conversations.Where(conversation =>
                conversation.TenantId == scope.TenantId &&
                conversation.OrganizationId == scope.OrganizationId);
        }

        private void EnsureCurrentScope(ConversationModel conversation)
        {
            var scope = _scopeAccessor.Current;
            if (conversation.TenantId != scope.TenantId ||
                conversation.OrganizationId != scope.OrganizationId)
            {
                throw new KeyNotFoundException($"Conversation with ID {conversation.Id} was not found.");
            }
        }
    }
}
