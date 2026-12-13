using Domain_Layer.Models;

namespace Application_Layer.Common;

/// <summary>
/// En arbetsdag sedd av den som schemalägger, tillsammans med namnet på den
/// salong dagen ligger på.
///
/// <para>Namnet följer med av en anledning: schemavyn visar personens alla dagar
/// oavsett salong, och utan namnet ser en dag på en annan salong ut som en dag
/// här. Den som schemalägger skulle då tro att hon redan är inbokad hos sig,
/// eller flytta dagen utan att veta varifrån.</para>
/// </summary>
/// <param name="IsAtCurrentLocation">
/// Om dagen ligger på salongen man arbetar i just nu. Servern avgör det, inte
/// gränssnittet — vilken salong som är den aktiva är ett scope-beslut och får
/// aldrig härledas ur något klienten råkar ha i minnet.
/// </param>
public sealed record ScheduledWorkDay(
    EmployeeWorkDayModel Day,
    string LocationName,
    bool IsAtCurrentLocation);
