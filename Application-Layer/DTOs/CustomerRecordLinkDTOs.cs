namespace Application_Layer.DTOs;

/// <summary>
/// ADR 0022: vad kontot kan göra med klinikens kundpost just nu. Innehåller
/// medvetet inga uppgifter om posten — kontot får veta att en koppling är
/// möjlig, inte vad kliniken har registrerat.
/// </summary>
public sealed class CustomerRecordLinkStatusDTO
{
    /// <summary>Kontot är redan kopplat till klinikens kundpost.</summary>
    public bool IsLinked { get; set; }

    /// <summary>Det finns exakt en okopplad post med kontots verifierade e-post.</summary>
    public bool CanLink { get; set; }

    /// <summary>
    /// Flera poster delar adressen. Kliniken måste reda ut det — servern slår
    /// aldrig ihop tvetydiga poster automatiskt.
    /// </summary>
    public bool RequiresClinicAssistance { get; set; }

    /// <summary>Kontots e-post är inte bekräftad, så ingen koppling är möjlig.</summary>
    public bool RequiresConfirmedEmail { get; set; }
}
