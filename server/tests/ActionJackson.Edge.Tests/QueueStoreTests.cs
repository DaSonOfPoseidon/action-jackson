using ActionJackson.Core;
using ActionJackson.Core.Booking;
using ActionJackson.Core.Offline;
using ActionJackson.Edge.Offline;
using ActionJackson.Edge.Platform;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ActionJackson.Edge.Tests;

public sealed class QueueStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 18, 0, 0, TimeSpan.Zero);

    private readonly DataDir data = new();

    public void Dispose() => data.Dispose();

    private EdgeDatabase Database() =>
        new(
            EdgeSettings.Load(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Edge:Key"] = new string('k', 32),
                ["Edge:ApiUrl"] = "http://127.0.0.1:9",
                ["Edge:DataDir"] = data.Path,
            }).Build()),
            NullLogger<EdgeDatabase>.Instance);

    private QueueStore Open() => new(Database());

    private string File => Path.Combine(data.Path, EdgeDatabase.FileName);

    // A row that can be taken in. Everything is a parameter a test changes; the key is a new one unless given.
    internal static NewQueued Row(
        string? key = null,
        Site site = Site.Lan,
        QueuedKind kind = QueuedKind.Consultation,
        string email = "a@example.test",
        string? quote = null,
        DateTimeOffset? received = null,
        string? appointmentKind = null,
        DateTimeOffset? starts = null,
        TimeSpan? length = null,
        string hash = "hash") =>
        new(
            key ?? Guid.NewGuid().ToString("D"),
            site,
            kind,
            hash,
            "{\"body\":true}"u8.ToArray(),
            email,
            quote,
            appointmentKind,
            starts,
            starts is null ? null : starts + (length ?? TimeSpan.FromHours(2)),
            "203.0.113.9",
            "Test/1.0",
            received ?? Now);

    private static BookingRefusal? Allow(QueueStore.QueueView view) => null;

    private SqliteConnection Raw()
    {
        var connection = new SqliteConnection($"Data Source={File};Pooling=False");
        connection.Open();
        return connection;
    }

    private long Count(string sql)
    {
        using var connection = Raw();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    [Fact]
    public void A_request_that_is_taken_is_on_disk_for_a_store_opened_afterwards()
    {
        var store = Open();
        var row = Row(kind: QueuedKind.Booking, quote: "12345678", appointmentKind: "survey", starts: Now.AddDays(2));

        var admission = store.Admit(row, Allow);

        Assert.Equal(AdmissionKind.Taken, admission.Kind);
        var reopened = Open().NextDue(Now, 0)!;
        Assert.Equal(admission.Id, reopened.Id);
        Assert.Equal(row.Key, reopened.Key);
        Assert.Equal(row.Body, reopened.Body);
        Assert.Equal("203.0.113.9", reopened.ClientIp);
        Assert.Equal("Test/1.0", reopened.UserAgent);
        Assert.Equal(Now, reopened.ReceivedAt);
        Assert.Equal("survey", reopened.AppointmentKind);
        Assert.Equal(0, reopened.Attempts);
    }

    [Fact]
    public void A_key_that_has_a_row_is_answered_from_it_and_nothing_is_inserted()
    {
        var store = Open();
        var first = Row(key: "0f8fad5b-d9cb-469f-a165-70867728950e", hash: "one");
        store.Admit(first, Allow);

        var again = store.Admit(Row(key: first.Key, hash: "two"), _ => throw new InvalidOperationException("the rules are not asked"));

        Assert.Equal(AdmissionKind.Existing, again.Kind);
        Assert.Equal("one", again.Existing!.RequestHash);
        Assert.Equal(1, Count("SELECT COUNT(*) FROM queue"));
    }

    [Fact]
    public void A_refusal_of_the_rules_is_returned_and_nothing_is_inserted()
    {
        var store = Open();

        var admission = store.Admit(Row(), _ => BookingRefusal.Conflict("no"));

        Assert.Equal(AdmissionKind.Refused, admission.Kind);
        Assert.Equal(409, admission.Refusal!.Status);
        Assert.Equal(0, Count("SELECT COUNT(*) FROM queue"));
    }

    [Fact]
    public void The_queue_takes_500_unsent_requests_and_the_501st_is_not_taken()
    {
        var store = Open();
        for (var i = 0; i < 499; i++)
        {
            Assert.Equal(AdmissionKind.Taken, store.Admit(Row(), Allow).Kind);
        }

        Assert.Equal(AdmissionKind.Taken, store.Admit(Row(), Allow).Kind);
        Assert.Equal(500, store.Unsent());

        Assert.Equal(AdmissionKind.Full, store.Admit(Row(), Allow).Kind);
        Assert.Equal(500, Count("SELECT COUNT(*) FROM queue"));

        // An answered request is no longer unsent: the queue takes one more.
        var first = store.NextDue(Now, 0)!;
        store.Answer(first.Id, QueueState.Done, Now, 201, null);
        Assert.Equal(499, store.Unsent());
        Assert.Equal(AdmissionKind.Taken, store.Admit(Row(), Allow).Kind);
    }

    [Fact]
    public void A_retry_of_a_taken_request_is_answered_even_when_the_queue_is_full()
    {
        var store = Open();
        var first = Row();
        store.Admit(first, Allow);
        for (var i = 0; i < 499; i++)
        {
            store.Admit(Row(), Allow);
        }

        Assert.Equal(AdmissionKind.Existing, store.Admit(Row(key: first.Key), Allow).Kind);
    }

    [Fact]
    public void An_insert_that_fails_is_thrown_and_leaves_no_row()
    {
        var store = Open();
        using (var connection = Raw())
        using (var command = connection.CreateCommand())
        {
            // What a full disk does to an insert: the statement is aborted.
            command.CommandText = "CREATE TRIGGER disk_full BEFORE INSERT ON queue BEGIN SELECT RAISE(ABORT, 'database or disk is full'); END";
            command.ExecuteNonQuery();
        }

        Assert.Throws<SqliteException>(() => store.Admit(Row(), Allow));

        Assert.Equal(0, Count("SELECT COUNT(*) FROM queue"));
    }

    [Fact]
    public void A_folder_whose_database_cannot_be_opened_takes_nothing()
    {
        System.IO.File.WriteAllText(File, new string('x', 4096));
        var store = Open();

        Assert.False(store.Available);
        Assert.Equal(AdmissionKind.Unavailable, store.Admit(Row(), Allow).Kind);
        Assert.Null(store.NextDue(Now, 0));
        Assert.False(store.AnyDue(Now));
        Assert.Empty(store.HeldTimes(Site.Lan, Now, Now));
    }

    [Fact]
    public void A_waiting_request_must_have_its_email_and_an_answered_one_may_have_none()
    {
        var store = Open();
        var waiting = store.Admit(Row(), Allow).Id;
        var answered = store.Admit(Row(email: "b@example.test"), Allow).Id;
        store.Answer(answered, QueueState.Done, Now, 201, null);

        using var connection = Raw();
        using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE queue SET email = NULL WHERE id = {waiting}";
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        command.CommandText = $"UPDATE queue SET email = NULL WHERE id = {answered}";
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    [Fact]
    public void An_answered_request_keeps_no_body_address_or_user_agent_and_the_database_refuses_one_that_does()
    {
        var store = Open();
        var admission = store.Admit(Row(), Allow);

        Assert.True(store.Answer(admission.Id, QueueState.Done, Now.AddMinutes(1), 201, null));

        using var connection = Raw();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT state, body, client_ip, user_agent, answer_status FROM queue";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("done", reader.GetString(0));
        Assert.True(reader.IsDBNull(1));
        Assert.True(reader.IsDBNull(2));
        Assert.True(reader.IsDBNull(3));
        Assert.Equal(201, reader.GetInt32(4));
        reader.Close();

        // The schema holds the promise too: a row that is not waiting cannot keep them, and one that waits must have its body.
        command.CommandText = "UPDATE queue SET body = x'00'";
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        command.CommandText = "UPDATE queue SET state = 'pending'";
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
    }

    [Fact]
    public void A_request_is_answered_once()
    {
        var store = Open();
        var id = store.Admit(Row(), Allow).Id;

        Assert.True(store.Answer(id, QueueState.Refused, Now, 409, null));
        Assert.False(store.Answer(id, QueueState.Done, Now, 201, null));

        Assert.Equal("refused", Text("SELECT state FROM queue"));
        Assert.Equal(409, Count("SELECT answer_status FROM queue"));
    }

    private string Text(string sql)
    {
        using var connection = Raw();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (string)command.ExecuteScalar()!;
    }

    [Fact]
    public void Only_a_row_answered_more_than_48_hours_ago_is_deleted_and_a_waiting_one_never()
    {
        var store = Open();
        var waiting = store.Admit(Row(received: Now.AddDays(-30)), Allow).Id;
        var old = store.Admit(Row(), Allow).Id;
        var recent = store.Admit(Row(), Allow).Id;
        store.Answer(old, QueueState.Done, Now.AddHours(-48).AddSeconds(-1), 201, null);
        store.Answer(recent, QueueState.Refused, Now.AddHours(-48).AddSeconds(1), 400, null);

        Assert.Equal(1, store.DeleteOld(Now, null));

        Assert.Equal(0, Count($"SELECT COUNT(*) FROM queue WHERE id = {old}"));
        Assert.Equal(1, Count($"SELECT COUNT(*) FROM queue WHERE id = {recent}"));
        Assert.Equal(1, Count($"SELECT COUNT(*) FROM queue WHERE id = {waiting}"));
        Assert.Equal(1, store.DeleteOld(Now.AddYears(1), null));
        Assert.Equal(1, Count($"SELECT COUNT(*) FROM queue WHERE id = {waiting}"));
    }

    // A booked row (the API's 201 Scheduled) answered `ago` before Now, whose appointment starts `startsIn` after Now.
    private long Booked(QueueStore store, TimeSpan ago, TimeSpan startsIn, string email = "a@example.test", string quote = "11111111", string status = "Scheduled")
    {
        var id = store.Admit(
            Row(kind: QueuedKind.Booking, quote: quote, appointmentKind: "survey", starts: Now + startsIn, email: email, received: Now - ago - TimeSpan.FromMinutes(10)),
            Allow).Id;
        store.Answer(id, QueueState.Done, Now - ago, 201, status);
        return id;
    }

    [Fact]
    public void A_booked_time_no_snapshot_has_caught_up_with_is_not_deleted_at_48_hours_and_a_snapshot_five_minutes_after_the_answer_lets_it_go()
    {
        var store = Open();
        var answeredAgo = TimeSpan.FromHours(100);
        var id = Booked(store, answeredAgo, TimeSpan.FromDays(20));
        var answered = Now - answeredAgo;

        // With no snapshot held, and with one made before the answer, or a tick short of five minutes after it: it still holds its time.
        Assert.Equal(0, store.DeleteOld(Now, null));
        Assert.Equal(0, store.DeleteOld(Now, answered.AddMinutes(-3)));
        Assert.Equal(0, store.DeleteOld(Now, answered.AddMinutes(5).AddTicks(-1)));
        Assert.Single(store.HeldTimes(Site.Lan, answered.AddMinutes(5).AddTicks(-1), Now));
        Assert.Equal(1, Count($"SELECT COUNT(*) FROM queue WHERE id = {id}"));

        // One as of five minutes after the answer holds it itself: the row goes (the same moment HeldTimes stops listing it).
        Assert.Empty(store.HeldTimes(Site.Lan, answered.AddMinutes(5), Now));
        Assert.Equal(1, store.DeleteOld(Now, answered.AddMinutes(5)));
        Assert.Equal(0, Count($"SELECT COUNT(*) FROM queue WHERE id = {id}"));
    }

    [Fact]
    public void A_row_that_stays_for_its_time_has_no_email_and_no_quote_number_after_48_hours_and_still_answers_its_key()
    {
        var store = Open();
        var key = Guid.NewGuid().ToString("D");
        var id = store.Admit(
            Row(key: key, kind: QueuedKind.Booking, quote: "11111111", appointmentKind: "survey", starts: Now.AddDays(20), hash: "the-hash"), Allow).Id;
        store.Answer(id, QueueState.Done, Now.AddHours(-48).AddSeconds(1), 201, "Scheduled");

        // Inside 48 hours the email still feeds the 24-hour rule.
        Assert.Equal(0, store.DeleteOld(Now, null));
        Assert.Equal("a@example.test", Text("SELECT email FROM queue"));
        Assert.Equal("11111111", Text("SELECT quote_number FROM queue"));

        store.DeleteOld(Now.AddSeconds(2), null);

        Assert.Equal(1, Count("SELECT COUNT(*) FROM queue WHERE email IS NULL AND quote_number IS NULL AND body IS NULL AND client_ip IS NULL AND user_agent IS NULL"));
        var answer = store.Find(key)!;
        Assert.Equal("the-hash", answer.RequestHash);
        Assert.Equal(Now.AddDays(20), answer.StartsAt);
        Assert.Equal("survey", answer.AppointmentKind);
    }

    [Fact]
    public void A_cleared_row_is_what_the_cooldown_and_the_24_hour_rule_never_look_at_because_they_look_back_a_day_at_most()
    {
        var store = Open();
        Booked(store, TimeSpan.FromHours(49), TimeSpan.FromDays(20));
        store.DeleteOld(Now, null);

        store.Admit(Row(email: "z@example.test"), view =>
        {
            Assert.False(view.BookingBookedSince(Site.Lan, "a@example.test", Now - PublicRefusals.BookingInterval));
            Assert.False(view.ConsultationSince(Site.Lan, "a@example.test", Now - PublicRefusals.ConsultationCooldown));
            Assert.False(view.QuoteUnsent(Site.Lan, "11111111"));
            return null;
        });
    }

    [Fact]
    public void A_booked_time_is_deleted_once_its_end_has_passed_whatever_the_snapshot_and_a_booking_still_ahead_is_not()
    {
        var store = Open();
        var past = Booked(store, TimeSpan.FromHours(100), TimeSpan.FromDays(-3), quote: "11111111");
        var running = Booked(store, TimeSpan.FromHours(100), -TimeSpan.FromHours(1), email: "b@example.test", quote: "22222222");
        var ahead = Booked(store, TimeSpan.FromHours(100), TimeSpan.FromHours(1), email: "c@example.test", quote: "33333333");

        // The survey is two hours: the one that started an hour ago still has an hour to run.
        Assert.Equal(1, store.DeleteOld(Now, null));
        Assert.Equal(0, Count($"SELECT COUNT(*) FROM queue WHERE id = {past}"));
        Assert.Equal(2, Count($"SELECT COUNT(*) FROM queue WHERE id IN ({running}, {ahead})"));
        Assert.Equal(1, store.DeleteOld(Now.AddHours(1), null));
        Assert.Equal(0, Count($"SELECT COUNT(*) FROM queue WHERE id = {running}"));
        // The one ahead still holds its time for a snapshot made before its answer, and the ended ones no longer list as held.
        Assert.Single(store.HeldTimes(Site.Lan, Now.AddHours(-101), Now.AddHours(1)));
    }

    [Fact]
    public void A_review_a_refusal_and_a_consultation_hold_nothing_so_they_go_at_48_hours_with_no_snapshot()
    {
        var store = Open();
        Booked(store, TimeSpan.FromHours(49), TimeSpan.FromDays(20), email: "a@example.test", quote: "11111111", status: "NeedsReview");
        var refused = store.Admit(Row(kind: QueuedKind.Booking, quote: "22222222", appointmentKind: "survey", starts: Now.AddDays(21), email: "b@example.test"), Allow).Id;
        store.Answer(refused, QueueState.Refused, Now.AddHours(-49), 404, null);
        var consultation = store.Admit(Row(email: "c@example.test"), Allow).Id;
        store.Answer(consultation, QueueState.Done, Now.AddHours(-49), 201, null);
        var waiting = store.Admit(Row(kind: QueuedKind.Booking, quote: "44444444", appointmentKind: "survey", starts: Now.AddDays(22), email: "d@example.test", received: Now.AddDays(-30)), Allow).Id;

        Assert.Equal(3, store.DeleteOld(Now, null));

        Assert.Equal([waiting], Enumerable.Range(1, 10).Where(i => Count($"SELECT COUNT(*) FROM queue WHERE id = {i}") == 1).Select(i => (long)i));
        Assert.Equal("d@example.test", Text("SELECT email FROM queue"));
    }

    [Fact]
    public void The_wait_after_a_failed_send_doubles_from_one_minute_to_an_hour()
    {
        var minutes = Enumerable.Range(1, 9).Select(attempts => (int)QueueStore.Backoff(attempts).TotalMinutes).ToArray();

        Assert.Equal([1, 2, 4, 8, 16, 32, 60, 60, 60], minutes);
        Assert.Equal(60, (int)QueueStore.Backoff(int.MaxValue).TotalMinutes);
    }

    [Fact]
    public void A_failed_send_counts_an_attempt_and_the_row_is_due_again_after_its_wait_and_never_given_up()
    {
        var store = Open();
        var id = store.Admit(Row(), Allow).Id;
        var at = Now;
        for (var attempt = 1; attempt <= 100; attempt++)
        {
            Assert.Equal(attempt, store.Failed(id, at));
            var wait = QueueStore.Backoff(attempt);
            Assert.Null(store.NextDue(at + wait - TimeSpan.FromTicks(1), 0));
            Assert.Equal(id, store.NextDue(at + wait, 0)!.Id);
            Assert.False(store.AnyDue(at + wait - TimeSpan.FromTicks(1)));
            Assert.True(store.AnyDue(at + wait));
            at += wait;
        }

        Assert.Equal(100, store.NextDue(at, 0)!.Attempts);
    }

    [Fact]
    public void The_due_rows_come_oldest_first_and_a_row_that_waits_does_not_hold_back_the_ones_after_it()
    {
        var store = Open();
        var first = store.Admit(Row(), Allow).Id;
        var second = store.Admit(Row(), Allow).Id;
        var third = store.Admit(Row(), Allow).Id;
        store.Failed(first, Now);

        var due = new List<long>();
        long after = 0;
        while (store.NextDue(Now, after) is { } next)
        {
            due.Add(next.Id);
            after = next.Id;
        }

        Assert.Equal([second, third], due);
    }

    [Fact]
    public void A_row_answered_by_a_failed_attempt_count_is_not_changed_when_it_is_no_longer_waiting()
    {
        var store = Open();
        var id = store.Admit(Row(), Allow).Id;
        store.Answer(id, QueueState.Done, Now, 201, null);

        Assert.Equal(0, store.Failed(id, Now));
    }

    [Fact]
    public void Two_requests_with_one_key_that_arrive_together_make_one_row()
    {
        var store = Open();
        var key = Guid.NewGuid().ToString("D");

        var kinds = Enumerable.Range(0, 16).AsParallel().WithDegreeOfParallelism(16)
            .Select(_ => store.Admit(Row(key: key), Allow).Kind)
            .ToList();

        Assert.Equal(1, kinds.Count(kind => kind == AdmissionKind.Taken));
        Assert.Equal(15, kinds.Count(kind => kind == AdmissionKind.Existing));
        Assert.Equal(1, Count("SELECT COUNT(*) FROM queue"));
    }

    [Fact]
    public void A_rule_and_the_insert_are_one_step_so_two_requests_it_would_refuse_together_are_not_both_taken()
    {
        var store = Open();

        var kinds = Enumerable.Range(0, 16).AsParallel().WithDegreeOfParallelism(16)
            .Select(_ => store.Admit(
                Row(),
                view => view.ConsultationSince(Site.Lan, "a@example.test", Now.AddMinutes(-10)) ? BookingRefusal.Conflict("cooldown") : null).Kind)
            .ToList();

        Assert.Equal(1, kinds.Count(kind => kind == AdmissionKind.Taken));
        Assert.Equal(15, kinds.Count(kind => kind == AdmissionKind.Refused));
    }

    [Fact]
    public void The_rules_ask_by_site_and_email_and_by_kind_and_state()
    {
        var store = Open();
        var consultation = store.Admit(Row(), Allow).Id;
        var booking = store.Admit(Row(kind: QueuedKind.Booking, quote: "11111111", appointmentKind: "survey", starts: Now.AddDays(1), received: Now.AddHours(-30)), Allow).Id;
        QueueStore.QueueView? view = null;
        store.Admit(Row(email: "other@example.test"), v =>
        {
            view = v;
            Assert.True(v.ConsultationSince(Site.Lan, "a@example.test", Now.AddMinutes(-1)));
            Assert.False(v.ConsultationSince(Site.Car, "a@example.test", Now.AddMinutes(-1)));
            Assert.False(v.ConsultationSince(Site.Lan, "b@example.test", Now.AddMinutes(-1)));
            Assert.False(v.ConsultationSince(Site.Lan, "a@example.test", Now.AddMinutes(1)));
            Assert.True(v.BookingUnsent(Site.Lan, "a@example.test"));
            Assert.False(v.BookingUnsent(Site.Car, "a@example.test"));
            Assert.True(v.QuoteUnsent(Site.Lan, "11111111"));
            Assert.False(v.QuoteUnsent(Site.Car, "11111111"));
            Assert.False(v.QuoteUnsent(Site.Lan, "22222222"));
            Assert.False(v.BookingBookedSince(Site.Lan, "a@example.test", Now.AddHours(-48)));
            return null;
        });
        Assert.NotNull(view);

        // Answered: the consultation still counts for the cooldown (sent), the booking for the 24 hours (booked), not for "unsent".
        store.Answer(consultation, QueueState.Done, Now, 201, null);
        store.Answer(booking, QueueState.Done, Now, 201, "NeedsReview");
        store.Admit(Row(email: "third@example.test"), v =>
        {
            Assert.True(v.ConsultationSince(Site.Lan, "a@example.test", Now.AddMinutes(-1)));
            Assert.False(v.BookingUnsent(Site.Lan, "a@example.test"));
            Assert.False(v.QuoteUnsent(Site.Lan, "11111111"));
            Assert.True(v.BookingBookedSince(Site.Lan, "a@example.test", Now.AddHours(-31)));
            Assert.False(v.BookingBookedSince(Site.Lan, "a@example.test", Now.AddHours(-29)));
            return null;
        });
    }

    [Fact]
    public void A_refused_request_counts_for_no_rule()
    {
        var store = Open();
        var consultation = store.Admit(Row(), Allow).Id;
        var booking = store.Admit(Row(kind: QueuedKind.Booking, quote: "11111111", appointmentKind: "survey", starts: Now.AddDays(1)), Allow).Id;
        store.Answer(consultation, QueueState.Refused, Now, 400, null);
        store.Answer(booking, QueueState.Refused, Now, 404, null);

        store.Admit(Row(email: "third@example.test"), v =>
        {
            Assert.False(v.ConsultationSince(Site.Lan, "a@example.test", Now.AddDays(-1)));
            Assert.False(v.BookingUnsent(Site.Lan, "a@example.test"));
            Assert.False(v.BookingBookedSince(Site.Lan, "a@example.test", Now.AddDays(-1)));
            Assert.False(v.QuoteUnsent(Site.Lan, "11111111"));
            return null;
        });
    }

    [Fact]
    public void An_unsent_booking_holds_its_time_for_its_own_site_only()
    {
        var store = Open();
        var start = Now.AddDays(2);
        store.Admit(Row(kind: QueuedKind.Booking, quote: "11111111", appointmentKind: "whole-home-install", starts: start, length: TimeSpan.FromHours(12)), Allow);

        var held = Assert.Single(store.HeldTimes(Site.Lan, Now, Now));
        Assert.Equal(new BookedSlot(start, start.AddHours(12), "whole-home-install"), held);
        Assert.Empty(store.HeldTimes(Site.Car, Now, Now));
    }

    [Fact]
    public void A_booked_time_is_held_until_a_snapshot_at_least_five_minutes_after_the_answer_and_a_review_or_refusal_holds_none()
    {
        var store = Open();
        var scheduled = store.Admit(Row(kind: QueuedKind.Booking, quote: "11111111", appointmentKind: "survey", starts: Now.AddDays(2), email: "a@example.test"), Allow).Id;
        var review = store.Admit(Row(kind: QueuedKind.Booking, quote: "22222222", appointmentKind: "survey", starts: Now.AddDays(3), email: "b@example.test"), Allow).Id;
        var refused = store.Admit(Row(kind: QueuedKind.Booking, quote: "33333333", appointmentKind: "survey", starts: Now.AddDays(4), email: "c@example.test"), Allow).Id;
        var answered = Now.AddMinutes(10);
        store.Answer(scheduled, QueueState.Done, answered, 201, "Scheduled");
        store.Answer(review, QueueState.Done, answered, 201, "NeedsReview");
        store.Answer(refused, QueueState.Refused, answered, 404, null);

        // A snapshot made before the answer, at it, and one tick short of five minutes after it still lacks the booking.
        Assert.Single(store.HeldTimes(Site.Lan, answered.AddMinutes(-3), answered));
        Assert.Single(store.HeldTimes(Site.Lan, answered, answered));
        Assert.Single(store.HeldTimes(Site.Lan, answered.AddMinutes(5).AddTicks(-1), answered));

        // One as of five minutes after the answer has it.
        Assert.Empty(store.HeldTimes(Site.Lan, answered.AddMinutes(5), answered));
    }

    [Fact]
    public void The_stamp_is_a_fixed_width_so_that_text_order_is_time_order_and_round_trips()
    {
        var early = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(-6)).AddTicks(7);
        var late = early.AddTicks(1);

        Assert.True(string.CompareOrdinal(QueueStore.Stamp(early), QueueStore.Stamp(late)) < 0);
        Assert.Equal(early.UtcDateTime, QueueStore.ParseStamp(QueueStore.Stamp(early)).UtcDateTime);
        Assert.Equal(28, QueueStore.Stamp(early).Length);
        Assert.EndsWith("Z", QueueStore.Stamp(early));
    }
}
