public static class Interop
{
    static readonly StreamWriter Calls = new(Environment.GetEnvironmentVariable("INTEROP_CALLS")!) { AutoFlush = true };
    static readonly StreamReader Replies = new(Environment.GetEnvironmentVariable("INTEROP_REPLIES")!);

    static Interop() => Exec("program_started", 0);

    public static string Exec(string name, int line, params object[] args)
    {
        Calls.WriteLine(string.Join("\t", new object[] { name, line }.Concat(args)));

        var reply = (Replies.ReadLine() ?? "").Split('\t', 2);
        if (reply[0] != "ok") Environment.Exit(1);
        return reply.Length > 1 ? reply[1] : "";
    }
}
