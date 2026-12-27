int Double(int number)
{
    var doubled = number * 2;
    return doubled;
}

var total = 0;
var seen = new List<int>();
for (var i = 1; i <= 2; i++)
{
    total += Double(i);
    seen.Add(i);
}

var name = "maze";
Action grow = () =>
{
    total += 100;
};
grow();
Console.WriteLine($"{name} {total}");
total = 0;
var tab = '\t';
var path = @"C:\maze";
