using Application_Layer.Common;
using Application_Layer.Interfaces;
using Domain_Layer.Models;
using FakeItEasy;

namespace Test_Layer.ConversationTests;

[TestFixture]
public class ConversationAccessServiceTests
{
    private IConversationRepository _conversationRepository = null!;
    private ConversationAccessService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _conversationRepository = A.Fake<IConversationRepository>();
        _service = new ConversationAccessService(_conversationRepository);
    }

    [Test]
    public async Task GetForUserAsync_WhenUserIsParticipant_ReturnsConversation()
    {
        var userId = Guid.NewGuid();
        var conversation = CreateConversation(userId);
        A.CallTo(() => _conversationRepository.GetByIdAsync(conversation.Id))
            .Returns(conversation);

        var result = await _service.GetForUserAsync(conversation.Id, userId.ToString());

        Assert.That(result, Is.SameAs(conversation));
    }

    [Test]
    public async Task GetForUserAsync_WhenUserIsNotParticipant_ReturnsNull()
    {
        var conversation = CreateConversation(Guid.NewGuid());
        A.CallTo(() => _conversationRepository.GetByIdAsync(conversation.Id))
            .Returns(conversation);

        var result = await _service.GetForUserAsync(conversation.Id, Guid.NewGuid().ToString());

        Assert.That(result, Is.Null);
    }

    [Test]
    public async Task GetForUserAsync_WhenGlobalAccessIsExplicit_ReturnsConversation()
    {
        var conversation = CreateConversation(Guid.NewGuid());
        A.CallTo(() => _conversationRepository.GetByIdAsync(conversation.Id))
            .Returns(conversation);

        var result = await _service.GetForUserAsync(
            conversation.Id,
            Guid.NewGuid().ToString(),
            allowAll: true);

        Assert.That(result, Is.SameAs(conversation));
    }

    [Test]
    public async Task GetForUserAsync_WithMalformedAuthenticatedId_FailsClosedWithoutQuerying()
    {
        var result = await _service.GetForUserAsync(Guid.NewGuid(), "not-a-guid");

        Assert.That(result, Is.Null);
        A.CallTo(() => _conversationRepository.GetByIdAsync(A<Guid>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task GetAllForUserAsync_FiltersOutOtherUsersConversations()
    {
        var userId = Guid.NewGuid();
        var ownConversation = CreateConversation(userId);
        var otherConversation = CreateConversation(Guid.NewGuid());
        A.CallTo(() => _conversationRepository.GetAllAsync())
            .Returns([ownConversation, otherConversation]);

        var result = await _service.GetAllForUserAsync(userId.ToString());

        Assert.That(result, Is.EqualTo(new[] { ownConversation }));
    }

    private static ConversationModel CreateConversation(Guid participantId) => new()
    {
        Id = Guid.NewGuid(),
        ParticipantIds = [participantId, Guid.NewGuid()],
        CreatedAt = DateTime.UtcNow
    };
}
