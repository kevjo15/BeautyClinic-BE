namespace Domain_Layer.Common
{
    /// <summary>
    /// Booking times are stored as Swedish wall-clock time (Kind Unspecified).
    /// Comparisons against "now" must therefore use the Swedish clock,
    /// not the server clock (Azure runs in UTC).
    /// </summary>
    public static class SwedishTime
    {
        private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");

        public static DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone);

        /// <summary>
        /// Svensk väggtid → UTC. Behövs när en bokningstid ska jämföras med
        /// UTC-baserade livslängder, t.ex. hanteringslänkens utgång (ADR 0022).
        /// </summary>
        public static DateTime ToUtc(DateTime swedishWallTime)
        {
            var wallTime = DateTime.SpecifyKind(swedishWallTime, DateTimeKind.Unspecified);

            // Timmen som hoppas över vid sommartidsomställningen finns inte på
            // väggklockan. Flytta fram den i stället för att kasta.
            if (Zone.IsInvalidTime(wallTime))
            {
                wallTime = wallTime.AddHours(1);
            }

            return TimeZoneInfo.ConvertTimeToUtc(wallTime, Zone);
        }
    }
}
