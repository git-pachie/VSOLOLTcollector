using System.Net;
using Lextm.SharpSnmpLib;
using Microsoft.Data.SqlClient;
using VSOL.SNMP.Infrastructure.Snmp;

namespace VSOL.SNMP.Worker;

/// <summary>
/// "--validate": after the configuration checks pass, test the database and the OLT, then exit.
/// Used by install-service.ps1 before it creates the service. Messages never include secret values.
/// </summary>
public static class StartupChecks
{
    private static readonly string[] RequiredProcedures =
        ["dbo.usp_SnmpSaveOnuPoll", "dbo.usp_SnmpGetPendingNotifications"];

    /// <returns>Problems found; empty when everything works.</returns>
    public static async Task<IReadOnlyList<string>> RunAsync(string connectionString, SnmpOptions snmp, Serilog.ILogger log)
    {
        var problems = new List<string>();

        try
        {
            var builder = new SqlConnectionStringBuilder(connectionString) { ConnectTimeout = 15 };
            await using var connection = new SqlConnection(builder.ConnectionString);
            await connection.OpenAsync();
            log.Information("Database: connected to {Server}/{Database}", builder.DataSource, builder.InitialCatalog);
            foreach (var procedure in RequiredProcedures)
            {
                await using var command = new SqlCommand("SELECT OBJECT_ID(@Name, 'P')", connection);
                command.Parameters.AddWithValue("@Name", procedure);
                if (await command.ExecuteScalarAsync() is null or DBNull)
                    problems.Add($"Database: {procedure} not found. Run Deploy-Database.ps1, and add the login to role SnmpCollector.");
            }
        }
        catch (SqlException ex)
        {
            problems.Add($"Database: cannot connect ({ex.Number}: {ex.Message})");
        }

        try
        {
            var transport = new SnmpV2cTransport(new IPEndPoint(IPAddress.Parse(snmp.TargetIp), snmp.Port), snmp.Community!, snmp.TimeoutMs);
            var name = transport.Get(new ObjectIdentifier("1.3.6.1.2.1.1.5.0")).FirstOrDefault()?.Data.ToString();
            log.Information("OLT: {Ip} answered SNMP (sysName {Name})", snmp.TargetIp, name);
        }
        catch (Exception ex)
        {
            problems.Add($"OLT: {snmp.TargetIp} did not answer SNMP ({ex.GetType().Name}). Check the IP, the community and that the OLT allows this server.");
        }

        return problems;
    }
}
