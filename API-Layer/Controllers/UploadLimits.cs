namespace API_Layer.Controllers;

/// <summary>
/// Transport-nivåns tak för bilduppladdningar. Applikationsvalideringen tillåter
/// max 5 MB filinnehåll; taket lämnar utrymme för multipart-overhead men stoppar
/// stora kroppar INNAN controllern buffrar dem i minnet.
/// </summary>
public static class UploadLimits
{
    public const long MaxImageUploadRequestBytes = 6 * 1024 * 1024;
}
