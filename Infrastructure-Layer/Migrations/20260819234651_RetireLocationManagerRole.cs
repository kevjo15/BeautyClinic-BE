using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure_Layer.Migrations
{
    /// <summary>
    /// Salongsrollen Manager är borttagen ur modellen. Rollen lagras som text,
    /// så en rad som fortfarande säger "Manager" går inte längre att läsa — och
    /// den enda raden som hade den var administratörens, vilket gjorde att
    /// klinikens eget konto inte kunde lösa upp sitt scope.
    ///
    /// Ingen behörighet går förlorad: rollen gav ingenting utöver
    /// klinikmedlemskapet, och den som hade den var redan klinikadministratör.
    /// Salongsmedlemskapet svarar nu bara på var någon arbetar.
    ///
    /// Ingen schemaändring — bara rader som skrivs om.
    /// </summary>
    public partial class RetireLocationManagerRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE LocationMemberships SET Role = 'Employee' WHERE Role = 'Manager';");
        }

        /// <summary>
        /// Går inte att ångra. Vilka rader som var Manager finns inte kvar
        /// någonstans efter Up, och att gissa vore att dela ut en behörighet
        /// till fel person. Rollen finns dessutom inte längre i modellen, så en
        /// återställd rad skulle ändå inte gå att läsa.
        /// </summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new System.NotSupportedException(
                "RetireLocationManagerRole kan inte rullas tillbaka: vilka " +
                "medlemskap som var Manager är inte bevarat.");
        }
    }
}
