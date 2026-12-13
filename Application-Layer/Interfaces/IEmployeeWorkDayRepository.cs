using Application_Layer.Common;
using Domain_Layer.Models;

namespace Application_Layer.Interfaces;

public interface IEmployeeWorkDayRepository
{
    /// <summary>
    /// Dagar på den aktiva platsen. Svarar på "arbetar hon här" och används av
    /// arbetstidskontrollen och tillgängliga tider.
    /// </summary>
    Task<List<EmployeeWorkDayModel>> GetByEmployeeAndRangeAsync(string employeeId, DateOnly from, DateOnly to);

    /// <summary>
    /// Dagar oavsett salong, för den som schemalägger, med namnet på salongen
    /// dagen ligger på. Se implementationen för varför de två läsningarna måste
    /// skilja sig åt.
    /// </summary>
    Task<List<ScheduledWorkDay>> GetAcrossLocationsForSchedulingAsync(
        string employeeId,
        DateOnly from,
        DateOnly to);
    Task SetWorkDaysForRangeAsync(string employeeId, DateOnly from, DateOnly to, List<EmployeeWorkDayModel> workDays);
}
