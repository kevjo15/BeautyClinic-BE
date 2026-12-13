using System.Security.Cryptography;
using System.Text;
using Application_Layer.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure_Layer.Database;

/// <summary>Serializes one payment across requests/instances without holding a SQL transaction over Stripe.</summary>
public sealed class SqlPaymentReconciliationLock(ElsaBeautyDbContext database) : IPaymentReconciliationLock
{
    public async Task<IAsyncDisposable> AcquireAsync(string connectedAccountId, string paymentIntentId,
        CancellationToken cancellationToken)
    {
        var resource = "booking-payment:" + Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(connectedAccountId + ":" + paymentIntentId)));
        await database.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = database.Database.GetDbConnection().CreateCommand();
            command.CommandText = "DECLARE @status int; EXEC @status = sys.sp_getapplock @Resource=@resource, @LockMode='Exclusive', @LockOwner='Session', @LockTimeout=15000; SELECT @status;";
            var parameter = command.CreateParameter(); parameter.ParameterName = "@resource"; parameter.Value = resource;
            command.Parameters.Add(parameter);
            var status = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
            if (status < 0) throw new TimeoutException("Payment reconciliation is busy. Retry the same payment.");
            return new Lease(database, resource);
        }
        catch
        {
            await database.Database.CloseConnectionAsync();
            throw;
        }
    }

    private sealed class Lease(ElsaBeautyDbContext database, string resource) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var command = database.Database.GetDbConnection().CreateCommand();
                command.CommandText = "EXEC sys.sp_releaseapplock @Resource=@resource, @LockOwner='Session';";
                var parameter = command.CreateParameter(); parameter.ParameterName = "@resource"; parameter.Value = resource;
                command.Parameters.Add(parameter);
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
            finally { await database.Database.CloseConnectionAsync(); }
        }
    }
}
