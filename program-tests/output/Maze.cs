using System.Runtime.CompilerServices;

public static class Maze
{
    public static void Move([CallerLineNumber] int line = 0) => Interop.Exec("move", line);

    public static void TurnLeft([CallerLineNumber] int line = 0) => Interop.Exec("turn_left", line);
}
