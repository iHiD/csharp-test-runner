# Program runs: `executed_lines`

When `bin/run-program.sh` runs a program built by `bin/build-program.sh`, the caller is told each line of `Program.cs` as it runs.
A caller can use the lines to play the run back one line at a time.

## The events

An event is one line on the calls pipe: `@`, a type, a tab, a line number of `Program.cs`, and for some types a tab and a JSON object.
An event gets no reply.
Calls and events share one pipe, so the caller reads them in the order they happened.

| Event | When | JSON |
|---|---|---|
| `@launched` | Once, before the program starts | `features`, with what the runner can do in a test run (`tests`) and in a program run (`programs`) |
| `@line` | Before each line runs | `depth`, and `variables` if any changed |
| `@variables` | When a method returns, if its last line changed a variable | `depth` and `variables` |
| `@lines_stopped` | After 10,000 `@line` events | None |

- `depth` is the number of the student's methods, local functions and lambdas that are running.
- `variables` on a `@line` event holds the local variables and parameters changed since the previous line of the same method call.
  So a change arrives with the line after the one that made it.
- No line follows a method's last line, so `@variables` carries what that line changed.
  Its line number is the line that made the change.
- Each value is text, cut at 100 characters.
  A list shows as `[1, 2]`, a dictionary as `{"a": 1}`, and an object of one of the student's own classes as `Robot { Position = 3 }`.
- After `@lines_stopped` the program carries on with no more line events, and its calls still reach the caller.

For example, this program:

```csharp
using static Maze;

var steps = 0;
for (var i = 0; i < 2; i++)
{
    Move();
    steps += 1;
}
```

sends these lines:

```
@launched	0	{"features":{"tests":["results_per_test","task_ids"],"programs":["stdout","executed_lines"]}}
@line	3	{"depth":0}
@line	4	{"depth":0,"variables":{"steps":"0"}}
@line	6	{"depth":0,"variables":{"i":"0"}}
program_started	0
move	6
@line	7	{"depth":0}
@line	4	{"depth":0,"variables":{"steps":"1"}}
@line	6	{"depth":0,"variables":{"i":"1"}}
move	6
@line	7	{"depth":0}
@line	4	{"depth":0,"variables":{"steps":"2"}}
@variables	4	{"depth":0,"variables":{"i":"2"}}
```

## How it works

.NET has no hook that calls you on every line.
A compiled program comes with debug information, which marks the instruction where each statement begins and names the local variables.

1. `bin/build-program.sh` adds `line-trace/LineTrace.targets` to the build of the program.
2. Straight after the compiler runs, that file runs the rewriter (`src/LineTrace/Rewriter`).
   The rewriter opens the compiled assembly and its debug information with the Mono.Cecil library.
   In every method that comes from `Program.cs` it inserts a call at the start of the method, calls at each mark, and calls before each return.
3. The runtime library (`src/LineTrace/Runtime`) receives those calls while the program runs.
   It keeps a frame for each method call, works out which variables changed, and writes the events to the pipe named in `INTEROP_CALLS`.

The runtime library compares a number, a string or a bool with the value it saw last, and only turns it into text if it changed.
Anything else, such as a list, is turned into text at each line and the text is compared, because a list can change and still be the same object.

## What it leaves out

- Only `Program.cs` is traced.
  Other files run untraced.
- A field is not a local variable, so a method that changes a field of its own object shows no change on that line.
  The change shows on the caller's line if the caller holds the object in a variable.
  Static fields never show.
- Several statements on one line make one event.
  A statement that covers several lines reports its first line.
- In an iterator or an async method, a change made by the last line before the method returns or pauses is dropped.
- A lazy sequence shows as `<sequence>`, because listing it would run the student's code a second time.
  A `Span` is left out.
- A variable with a name that starts with `_` is left out, and so is `args` in a program with top-level statements.
- Each thread keeps its own depth, and events from two threads would mix.
  This has not been tried.
- A traced line costs a few microseconds, and a tight loop stays slower than an untraced one after the events stop.
