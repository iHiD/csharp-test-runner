# Program runs: `executed_lines`

When `bin/run-program.sh` runs a program built by `bin/build-program.sh`, the caller is told each line of `Program.cs` as it runs.
A caller can use the lines to play the run back one line at a time.

## The events

An event is one line on the calls pipe, made of fields separated by tabs.
The first field is `@` and the event's name.
An event gets no reply.
Calls and events share one pipe, so the caller reads them in the order they happened.

| Event | Fields | When |
|---|---|---|
| `@launched` | Each feature as a dotted name, such as `programs.executed_lines` | Once, before the program starts |
| `@line_started` | The line | Before each line of `Program.cs` runs |
| `@variable_changed` | The line that made the change, the variable's name, its value | Once for each local variable or parameter that a line changed |
| `@lines_stopped` | The line | After 10,000 `@line_started` events |

- Inside a field, a tab is written `\t`, a new line `\n`, a carriage return `\r` and a backslash `\\`.
- The changes a line made are sent before the next `@line_started` of the same method call, or before the method returns.
- If a line calls a method and then sets a variable from the result, the change arrives after the called method's lines, and it names the calling line.
- A method's parameters are sent as changes on the method's first line, straight after its `@line_started`.
- No event carries a depth.
- Each value is text, cut at 100 characters.
  A list shows as `[1, 2]`, a dictionary as `{"a": 1}`, and an object of one of the student's own classes as `Robot { Position = 3 }`.
- After `@lines_stopped` the program carries on with no more line or variable events, and its calls still reach the caller.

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
@launched	tests.results_per_test	tests.task_ids	programs.stdout	programs.executed_lines
@line_started	3
@variable_changed	3	steps	0
@line_started	4
@variable_changed	4	i	0
@line_started	6
program_started	0
move	6
@line_started	7
@variable_changed	7	steps	1
@line_started	4
@variable_changed	4	i	1
@line_started	6
move	6
@line_started	7
@variable_changed	7	steps	2
@line_started	4
@variable_changed	4	i	2
```

## How it works

.NET has no hook that calls you on every line.
A compiled program comes with debug information, which marks the instruction where each statement begins and names the local variables.

1. `bin/build-program.sh` adds `line-trace/LineTrace.targets` to the build of the program.
2. Straight after the compiler runs, that file runs the rewriter (`src/LineTrace/Rewriter`).
   The rewriter opens the compiled assembly and its debug information with the Mono.Cecil library.
   In every method that comes from `Program.cs` it inserts a call at the start of the method, calls at each mark, and calls before each return.
3. The runtime library (`src/LineTrace/Runtime`) receives those calls while the program runs.
   It keeps a frame for each method call, works out which variables changed and which line changed them, and writes the events to the pipe named in `INTEROP_CALLS`.

The runtime library compares a number, a string or a bool with the value it saw last, and only turns it into text if it changed.
Anything else, such as a list, is turned into text at each line and the text is compared, because a list can change and still be the same object.

## What it leaves out

- Only `Program.cs` is traced.
  Other files run untraced.
- A field is not a local variable, so a method that changes a field of its own object shows no change on that line.
  The change shows on the caller's line if the caller holds the object in a variable.
  Static fields never show.
- A variable that a lambda shares with the method around it is reported twice when the lambda changes it: on the lambda's line, and on the line that called the lambda.
- Several statements on one line make one event.
  A statement that covers several lines reports its first line.
- In an iterator or an async method, a change made by the last line before the method returns or pauses is dropped.
- A lazy sequence shows as `<sequence>`, because listing it would run the student's code a second time.
  A `Span` is left out.
- A variable with a name that starts with `_` is left out, and so is `args` in a program with top-level statements.
- Events from two threads would mix.
  This has not been tried.
- A traced line costs a few microseconds, and a tight loop stays slower than an untraced one after the events stop.
