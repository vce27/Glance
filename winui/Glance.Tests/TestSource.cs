namespace Glance.Tests;

internal static class TestSource
{
    public static string Fixture(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
        if (!File.Exists(path))
            throw new FileNotFoundException($"fixture missing: {name}", path);
        return File.ReadAllText(path);
    }

    public static string MethodBody(string source, string signatureNeedle)
    {
        var start = source.IndexOf(signatureNeedle, StringComparison.Ordinal);
        if (start < 0)
            throw new InvalidOperationException($"signature '{signatureNeedle}' not found");
        var brace = source.IndexOf('{', start);
        if (brace < 0)
            throw new InvalidOperationException($"no body for '{signatureNeedle}'");
        var depth = 0;
        for (var i = brace; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0) return source[brace..(i + 1)];
            }
        }
        throw new InvalidOperationException($"unbalanced braces after {signatureNeedle}");
    }

    public static void RunSta(Action action, int timeoutSeconds = 20)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(timeoutSeconds)))
            throw new TimeoutException($"STA test timed out after {timeoutSeconds}s");
        if (error is not null) throw error;
    }
}
