namespace ActionJackson.Api.Admin;

// One sign-in check at a time per account. Identity counts a failed password by reading the count and writing
// it back with the row's concurrency stamp, so parallel wrong guesses for one account are not all counted
// (each reads 0, one write wins): the lockout would take far more than five guesses. Taking turns makes the
// five exact. Accounts share a fixed set of locks by hash, so the memory is fixed however many emails are tried;
// two accounts that share a lock only wait for each other for the length of one password check.
internal sealed class AccountGate
{
    private const int Stripes = 64;

    private readonly SemaphoreSlim[] locks = Enumerable.Range(0, Stripes).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public async Task<IDisposable> EnterAsync(string email, CancellationToken cancellationToken)
    {
        var gate = locks[(uint)StringComparer.Ordinal.GetHashCode(email.ToUpperInvariant()) % Stripes];
        await gate.WaitAsync(cancellationToken);
        return new Release(gate);
    }

    private sealed class Release(SemaphoreSlim gate) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}
