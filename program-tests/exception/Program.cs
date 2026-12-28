Maze.Move();
Console.WriteLine(Count(new[] { 1, 2 }));

int First(int[] steps)
{
    return steps[3];
}

int Count(int[] steps)
{
    return First(steps) + 1;
}
