using System.Runtime.CompilerServices;
using System.Text;

namespace LineTrace;

public sealed class Frame
{
    internal Frame? Parent;
    internal int Depth;
    internal int Line;
    internal bool Muted;
    internal readonly Dictionary<string, string> Seen = new();
    internal readonly Dictionary<string, object> Values = new();
    internal Dictionary<string, string> Changes = new();
}

// The rewriter inserts calls to these methods into the student's compiled code.
// Each line is sent to the caller as it starts, on the pipe that carries the program's calls,
// so the caller reads lines and calls in the order they happened.
public static class Trace
{
    const int LineLimit = 10_000;

    static readonly Stream? Out = Open();

    // True when nobody is listening, and once the line limit is reached. The inserted code checks it before it does anything.
    public static bool Off = Out is null;

    static readonly ConditionalWeakTable<object, Frame> Resumable = new();
    static readonly object Lock = new();
    static readonly Frame Unused = new() { Muted = true };

    [ThreadStatic] static Frame? current;
    [ThreadStatic] static Frame? last;
    [ThreadStatic] internal static bool Formatting;
    static int lines;

    public static Frame Enter()
    {
        if (Off) return Unused;
        var parent = current;
        return new Frame { Parent = parent, Depth = parent is null ? 0 : parent.Depth + 1, Muted = Formatting };
    }

    // An iterator or async method runs as many calls to one object's MoveNext.
    // Keeping one frame per object stops every resume from reporting every variable again.
    public static Frame EnterFor(object stateMachine)
    {
        if (Off || Formatting) return Enter();
        var frame = Resumable.GetValue(stateMachine, _ => Enter());
        frame.Parent = current;
        return frame;
    }

    public static void Var<T>(Frame frame, string name, T value)
    {
        if (Off || frame.Muted || Formatting) return;
        // A number, a string or a bool can't change in place, so an equal value needs no formatting.
        // Anything else, such as a list, is formatted every time, because it can change and still be the same object.
        if (Immutable<T>.Is && value is not null)
        {
            if (frame.Values.TryGetValue(name, out var old) && old.Equals(value)) return;
            frame.Values[name] = value;
        }
        var text = Format.Value(value);
        if (frame.Seen.TryGetValue(name, out var seen) && seen == text) return;
        frame.Seen[name] = text;
        frame.Changes[name] = text;
    }

    // A variable that a lambda shares with the method around it. The lambda reports it
    // when the lambda changes it, so the value it has when the lambda starts is only noted.
    public static void Captured<T>(Frame frame, string name, T value)
    {
        if (Off || frame.Muted || Formatting) return;
        if (frame.Seen.ContainsKey(name)) Var(frame, name, value);
        else frame.Seen[name] = Format.Value(value);
    }

    // The event for a line carries the variables changed since the last line of the same method call.
    public static void Line(Frame frame, int line)
    {
        if (Off || frame.Muted || Formatting) return;
        current = frame;
        // Several statements on one line, such as the parts of a `for`, make one event.
        if (last == frame && frame.Line == line) return;
        lock (Lock)
        {
            if (++lines > LineLimit)
            {
                Off = true;
                Write($"@lines_stopped\t{line}");
                return;
            }
            frame.Line = line;
            last = frame;
            Write("line", frame);
        }
    }

    // No line follows a method's last one, so the variables that it changed get an event of their own.
    public static void Leave(Frame frame)
    {
        if (frame.Muted) return;
        current = frame.Parent;
        last = null;
        if (Off || frame.Changes.Count == 0) return;
        lock (Lock) Write("variables", frame);
    }

    static void Write(string type, Frame frame)
    {
        var text = new StringBuilder($"@{type}\t{frame.Line}\t{{\"depth\":{frame.Depth}");
        if (frame.Changes.Count > 0)
        {
            text.Append(",\"variables\":{").AppendJoin(',', frame.Changes.Select(v => $"{Format.Json(v.Key)}:{Format.Json(v.Value)}")).Append('}');
            frame.Changes = new();
        }
        Write(text.Append('}').ToString());
    }

    static void Write(string text) => Out!.Write(Encoding.UTF8.GetBytes(text + "\n"));

    static Stream? Open()
    {
        var path = Environment.GetEnvironmentVariable("INTEROP_CALLS");
        return path is null ? null : new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, bufferSize: 0);
    }

    static class Immutable<T>
    {
        internal static readonly bool Is = typeof(T).IsPrimitive || typeof(T).IsEnum || typeof(T) == typeof(string) || typeof(T) == typeof(decimal);
    }
}
