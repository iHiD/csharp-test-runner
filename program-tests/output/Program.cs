void Step()
{
    Maze.Move();
    Console.WriteLine("moved");
}

Console.WriteLine("Starting");
Step();
Console.Write("a\t"); Console.WriteLine("b\\c");
Console.Write("{0} moves", 3);
