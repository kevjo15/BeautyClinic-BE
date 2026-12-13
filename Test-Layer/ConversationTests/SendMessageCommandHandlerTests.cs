using Application_Layer.Commands.MessageCommands.SendMessage;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Domain_Layer.Common;
using Domain_Layer.Models;
using FakeItEasy;

namespace Test_Layer.ConversationTests;

[TestFixture]
public class SendMessageCommandHandlerTests
{
    private IConversationRepository _conversationRepository = null!;
    private IConversationAccessService _conversationAccessService = null!;
    private IMessageRepository _messageRepository = null!;
    private IApplicationMapper _mapper = null!;
    private SendMessageCommandHandler _handler = null!;

    [SetUp]
    public void SetUp()
    {
        _conversationRepository = A.Fake<IConversationRepository>();
        _conversationAccessService = A.Fake<IConversationAccessService>();
        _messageRepository = A.Fake<IMessageRepository>();
        _mapper = A.Fake<IApplicationMapper>();
        _handler = new SendMessageCommandHandler(
            _conversationRepository,
            _conversationAccessService,
            _messageRepository,
            _mapper);
    }

    [Test]
    public async Task Handle_WhenUserCannotAccessConversation_ReturnsNotFoundWithoutWriting()
    {
        var command = CreateCommand(Guid.NewGuid(), Guid.NewGuid());
        A.CallTo(() => _conversationAccessService.GetForUserAsync(
                command.MessageDto.ConversationId,
                command.UserId,
                false))
            .Returns((ConversationModel?)null);

        var result = await _handler.Handle(command, CancellationToken.None);

        Assert.That(result.Successful, Is.False);
        Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.NotFound));
        A.CallTo(() => _messageRepository.CreateAsync(A<MessageModel>._))
            .MustNotHaveHappened();
        A.CallTo(() => _conversationRepository.UpdateAsync(A<ConversationModel>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_UsesAuthenticatedUserAndServerTimeInsteadOfClientMetadata()
    {
        var authenticatedUserId = Guid.NewGuid();
        var spoofedSenderId = Guid.NewGuid();
        var spoofedMessageId = Guid.NewGuid();
        var conversation = new ConversationModel
        {
            Id = Guid.NewGuid(),
            ParticipantIds = [authenticatedUserId, Guid.NewGuid()]
        };
        var command = CreateCommand(conversation.Id, authenticatedUserId, spoofedSenderId);
        command.MessageDto.Id = spoofedMessageId;
        var persistedMessage = new MessageModel
        {
            Id = spoofedMessageId,
            SenderId = spoofedSenderId,
            SentAt = DateTime.UtcNow.AddYears(-1),
            Content = command.MessageDto.Content
        };
        var before = DateTime.UtcNow;

        A.CallTo(() => _conversationAccessService.GetForUserAsync(
                conversation.Id,
                authenticatedUserId.ToString(),
                false))
            .Returns(conversation);
        A.CallTo(() => _mapper.ToMessageModel(command.MessageDto))
            .Returns(persistedMessage);

        var result = await _handler.Handle(command, CancellationToken.None);

        Assert.That(result.Successful, Is.True);
        Assert.That(result.Data!.MessageId, Is.EqualTo(persistedMessage.Id));
        Assert.That(result.Data.SenderId, Is.EqualTo(authenticatedUserId));
        Assert.That(result.Data.SentAt, Is.EqualTo(persistedMessage.SentAt));
        Assert.That(persistedMessage.Id, Is.Not.EqualTo(spoofedMessageId));
        Assert.That(persistedMessage.SenderId, Is.EqualTo(authenticatedUserId));
        Assert.That(persistedMessage.ConversationId, Is.EqualTo(conversation.Id));
        Assert.That(persistedMessage.SentAt, Is.InRange(before, DateTime.UtcNow));
        Assert.That(command.MessageDto.SenderId, Is.EqualTo(spoofedSenderId));
        Assert.That(command.MessageDto.SentAt, Is.EqualTo(DateTime.UtcNow.AddYears(-1)).Within(TimeSpan.FromSeconds(1)));
        Assert.That(conversation.LastMessageAt, Is.EqualTo(persistedMessage.SentAt));
        A.CallTo(() => _messageRepository.CreateAsync(persistedMessage))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _conversationRepository.UpdateAsync(conversation))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public void Validator_AllowsLegacySenderIdBecauseHandlerAlwaysOverwritesIt()
    {
        var command = CreateCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var validator = new SendMessageCommandValidator();

        var result = validator.Validate(command);

        Assert.That(result.IsValid, Is.True);
    }

    private static SendMessageCommand CreateCommand(
        Guid conversationId,
        Guid authenticatedUserId,
        Guid? senderId = null) => new()
    {
        UserId = authenticatedUserId.ToString(),
        MessageDto = new SendMessageDTO
        {
            ConversationId = conversationId,
            SenderId = senderId ?? Guid.Empty,
            Content = "Hej",
            SentAt = DateTime.UtcNow.AddYears(-1)
        }
    };
}
