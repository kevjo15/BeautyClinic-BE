using Application_Layer.Commands.WorkDayCommands.GenerateWorkDays;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Models;
using FakeItEasy;

namespace Test_Layer.BookingTests;

/// <summary>
/// Hur långt fram schemat får fyllas i ett svep.
///
/// Taket var 90 dagar, vilket ligger en dag under ett kvartal — så det mest
/// naturliga valet en salong gör, "fyll kvartalet", avvisades. Gränsen fanns
/// dessutom bara i koden: inget test beskrev den, och gränssnittet kunde därför
/// erbjuda perioder servern vägrade utan att något upptäckte det.
/// </summary>
[TestFixture]
public class GenerateWorkDaysRangeTests
{
    private IEmployeeScheduleRepository _scheduleRepository = null!;
    private IEmployeeWorkDayRepository _workDayRepository = null!;
    private IBookingAuthorizationService _authorization = null!;
    private ILocationStaffRepository _locationStaff = null!;
    private IAuditEventWriter _audit = null!;

    [SetUp]
    public void SetUp()
    {
        _scheduleRepository = A.Fake<IEmployeeScheduleRepository>();
        _workDayRepository = A.Fake<IEmployeeWorkDayRepository>();
        _authorization = A.Fake<IBookingAuthorizationService>();
        _locationStaff = A.Fake<ILocationStaffRepository>();
        _audit = A.Fake<IAuditEventWriter>();

        A.CallTo(() => _locationStaff.IsActiveEmployeeAsync(A<string>._)).Returns(true);
        A.CallTo(() => _scheduleRepository.GetByEmployeeIdAsync(A<string>._))
            .Returns(new List<EmployeeScheduleModel>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    EmployeeId = "employee-1",
                    DayOfWeek = DayOfWeek.Monday,
                    StartTime = new TimeSpan(9, 0, 0),
                    EndTime = new TimeSpan(17, 0, 0),
                },
            });
    }

    private GenerateWorkDaysCommandHandler CreateHandler() => new(
        _workDayRepository, _scheduleRepository, _authorization, _locationStaff, _audit);

    private static GenerateWorkDaysCommand From(DateTime start, int days) => new()
    {
        EmployeeId = "employee-1",
        Dto = new GenerateWorkDaysDTO
        {
            From = start.ToString("yyyy-MM-dd"),
            To = start.AddDays(days - 1).ToString("yyyy-MM-dd"),
        },
    };

    /// <summary>
    /// De perioder gränssnittet erbjuder måste servern acceptera. Ett kvartal är
    /// 91 dagar och föll tidigare på en dag.
    /// </summary>
    [TestCase(7, TestName = "en vecka")]
    [TestCase(91, TestName = "tre månader")]
    [TestCase(182, TestName = "sex månader")]
    [TestCase(366, TestName = "ett år, taket")]
    public async Task A_period_the_interface_offers_is_accepted(int days)
    {
        var result = await CreateHandler().Handle(
            From(new DateTime(2026, 9, 1), days), CancellationToken.None);

        Assert.That(result.Successful, Is.True, result.Error);
    }

    /// <summary>
    /// Gränsen finns kvar. Utan tak kunde ett enda anrop be om årtionden.
    /// </summary>
    [Test]
    public async Task A_period_beyond_a_year_is_refused_with_a_reason_the_user_can_act_on()
    {
        var result = await CreateHandler().Handle(
            From(new DateTime(2026, 9, 1), 367), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(result.Error, Does.Contain("366"));

            // Texten ska säga vad kunden kan göra åt saken, inte hur koden är byggd.
            Assert.That(result.Error, Does.Not.Contain("generering"));
        });
    }
}
