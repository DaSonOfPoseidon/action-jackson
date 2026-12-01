using System.Text.RegularExpressions;
using ActionJackson.Core;
using Npgsql;

namespace ActionJackson.Data.Tests;

// The admin refuses to reject a quote that has an appointment in AppointmentStatuses.Blocking. The database's own
// idea of "an active appointment for a quote" is the filter of its unique partial index. The two must be the same
// set, in both schemas, as the migrations created them (a migration that has run is never edited).
public class ActiveAppointmentSetTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    [DbTheory]
    [InlineData("lan")]
    [InlineData("car")]
    public async Task The_one_active_appointment_per_quote_index_covers_exactly_the_blocking_statuses(string schema)
    {
        await using var connection = await database.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT indexdef FROM pg_indexes WHERE schemaname = @schema AND indexname = 'ix_appointments_quote_id'",
            connection);
        command.Parameters.AddWithValue("schema", schema);
        var definition = (string)(await command.ExecuteScalarAsync())!;

        var where = definition[definition.IndexOf("WHERE", StringComparison.Ordinal)..];
        var statuses = Regex.Matches(where, @"'([A-Za-z]+)'")
            .Select(match => match.Groups[1].Value)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Contains("UNIQUE", definition, StringComparison.Ordinal);
        Assert.Equal(AppointmentStatuses.Blocking.Select(status => status.ToString()).Order(StringComparer.Ordinal).ToList(), statuses);
    }
}
