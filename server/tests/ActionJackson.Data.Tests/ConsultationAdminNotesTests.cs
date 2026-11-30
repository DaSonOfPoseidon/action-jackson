using ActionJackson.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ActionJackson.Data.Tests;

// The admin notes column of consultation requests, in both business schemas.
public class ConsultationAdminNotesTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    private static ConsultationRequest Request(string? notes = null) => new()
    {
        RequestNumber = UniqueNumber.RandomEightDigits(),
        Name = "Test Customer",
        Email = "customer@example.com",
        SourceIp = "192.0.2.1",
        UserAgent = "tests",
        AdminNotes = notes,
    };

    [DbTheory]
    [InlineData("lan")]
    [InlineData("car")]
    public async Task The_column_is_nullable_text_in_each_business_schema(string schema)
    {
        var type = await Rows.ScalarAsync<string>(
            database,
            $"SELECT data_type || '/' || is_nullable FROM information_schema.columns WHERE table_schema = '{schema}' AND table_name = 'consultation_requests' AND column_name = 'admin_notes'");

        Assert.Equal("text/YES", type);
    }

    [DbFact]
    public async Task A_request_with_no_notes_keeps_them_null_and_notes_round_trip()
    {
        var plain = Request();
        var noted = Request("Called back, wants a Tuesday visit.");
        await using (var db = database.Car())
        {
            db.ConsultationRequests.AddRange(plain, noted);
            await db.SaveChangesAsync();
        }

        await using var read = database.Car();
        Assert.Null((await read.ConsultationRequests.SingleAsync(x => x.Id == plain.Id)).AdminNotes);
        Assert.Equal(
            "Called back, wants a Tuesday visit.",
            (await read.ConsultationRequests.SingleAsync(x => x.Id == noted.Id)).AdminNotes);
    }

    [DbFact]
    public async Task Notes_of_4000_characters_are_kept_and_4001_are_refused()
    {
        await using (var ok = database.Lan())
        {
            ok.ConsultationRequests.Add(Request(new string('n', 4000)));
            await ok.SaveChangesAsync();
        }

        await using var db = database.Lan();
        db.ConsultationRequests.Add(Request(new string('n', 4001)));
        var failure = await Rows.SaveFailureAsync(db);

        Assert.Equal("23514", failure?.SqlState);
        Assert.Equal("ck_consultation_requests_admin_notes", failure?.ConstraintName);
    }
}
