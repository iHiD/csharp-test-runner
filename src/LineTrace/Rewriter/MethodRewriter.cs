using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace LineTrace;

// Inserts calls to LineTrace.Trace into one method at a time:
//   - at the start, to open a frame;
//   - at each mark in the debug information where a source line begins (a "sequence point"),
//     to report the variables and then the line;
//   - before each return, to report the variables one last time and close the frame.
internal sealed class MethodRewriter
{
    readonly ModuleDefinition module;
    readonly TypeReference frameType;
    readonly FieldReference off;
    readonly MethodReference enter, enterFor, variable, captured, line, leave;
    readonly string sourceName;
    readonly string[] source;

    internal MethodRewriter(ModuleDefinition module, ModuleDefinition runtime, string sourcePath, string sourceName)
    {
        this.module = module;
        this.sourceName = sourceName;
        source = File.ReadAllLines(sourcePath);
        var trace = runtime.GetType("LineTrace.Trace");
        MethodReference Import(string name) => module.ImportReference(trace.Methods.Single(m => m.Name == name));
        frameType = module.ImportReference(runtime.GetType("LineTrace.Frame"));
        off = module.ImportReference(trace.Fields.Single(f => f.Name == "Off"));
        (enter, enterFor, variable, captured, line, leave) = (Import("Enter"), Import("EnterFor"), Import("Var"), Import("Captured"), Import("Line"), Import("Leave"));
    }

    internal bool Rewrite(MethodDefinition method)
    {
        var points = method.DebugInformation.SequencePoints
            .Where(p => !p.IsHidden && p.Document.Url == sourceName)
            .ToDictionary(p => p.Offset);
        // The compiler writes some methods itself, such as a record's ToString and the two halves of
        // `{ get; set; }`. Lambdas and local functions are also marked as written by it, and their names start with "<".
        var written = method.CustomAttributes.Any(a => a.AttributeType.Name == "CompilerGeneratedAttribute");
        if (points.Count == 0 || (written && !method.Name.StartsWith('<'))) return false;

        var body = method.Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var frame = new VariableDefinition(frameType);
        body.Variables.Add(frame);

        var locals = NamedLocals(method.DebugInformation.Scope, body).ToList();
        var closure = method.HasThis && IsGenerated(method.DeclaringType) ? SelfType(method.DeclaringType) : null;
        var resumable = closure is not null && method.Name == "MoveNext";
        var topLevel = method.Name == "<Main>$" || method.DeclaringType.Name.StartsWith("<<Main>$>");

        // A variable that is in scope but not yet assigned holds a zero or a null,
        // so it is reported only where every route to that place has stored to it.
        var assigned = Assignment.Before(body);
        bool Stored(object target, int offset) => assigned.TryGetValue(offset, out var targets) && targets.Contains(target);

        // An iterator or async method is entered part way through each time it resumes, so that
        // rule can't follow it. Its variables are fields, each with a recorded range of
        // instructions. A field is reported inside its range, after the first code that stores to it.
        var ranges = method.CustomDebugInformations.OfType<StateMachineScopeDebugInformation>().SelectMany(d => d.Scopes).ToList();
        var fieldStores = body.Instructions.Where(i => i.OpCode.Code == Code.Stfld).Select(i => (i.Offset, ((FieldReference)i.Operand).Name)).ToList();
        bool FieldLive(string name, int slot, int offset) =>
            slot <= ranges.Count && ranges[slot - 1].Start.Offset <= offset &&
            (ranges[slot - 1].End.IsEndOfMethod || offset < ranges[slot - 1].End.Offset) &&
            fieldStores.Any(s => s.Offset < offset && s.Name == name);

        List<Instruction> Snapshot(int offset)
        {
            var code = new List<Instruction>();
            void Report(string name, List<Instruction> load, TypeReference type, bool inClosure)
            {
                if (type is ByReferenceType byRef)
                {
                    type = byRef.ElementType;
                    load.Add(il.Create(OpCodes.Ldobj, type));
                }
                if (type.IsPointer || type.IsFunctionPointer || IsByRefLike(type)) return;

                // When a lambda uses a variable, the C# compiler moves it into a field of a hidden class.
                if (type.Name.Contains("DisplayClass") && type.Resolve() is { } hidden)
                {
                    foreach (var field in hidden.Fields.Where(f => !f.IsStatic && (inClosure || Stored(f.Name, offset))))
                        Report(field.Name, [.. load.Select(Copy), il.Create(OpCodes.Ldfld, FieldOn(field, type))], Substitute(field.FieldType, type), inClosure);
                    return;
                }
                // The compiler adds names of its own, such as "CS$<>8__locals0" and "<>1__state".
                // A name that starts with "_" is one the student chose not to use.
                if (!Regex.IsMatch(name, @"^\p{L}\w*$") || (topLevel && name == "args")) return;
                code.Add(il.Create(OpCodes.Ldloc, frame));
                code.Add(il.Create(OpCodes.Ldstr, name));
                code.AddRange(load);
                code.Add(il.Create(OpCodes.Call, new GenericInstanceMethod(inClosure && !resumable ? captured : variable) { GenericArguments = { type } }));
            }

            foreach (var parameter in method.Parameters)
                Report(parameter.Name, [il.Create(OpCodes.Ldarg, parameter)], parameter.ParameterType, false);
            foreach (var (local, name, start, end) in locals)
                if (start <= offset && offset < end && Stored(local, offset))
                    Report(name, [il.Create(OpCodes.Ldloc, local)], local.VariableType, false);

            // Inside a lambda, an iterator or an async method, the variables are fields of `this`.
            // "<total>5__2" is the compiler's name for a local called "total" that it moved there.
            if (closure is not null)
                foreach (var field in method.DeclaringType.Fields.Where(f => !f.IsStatic))
                {
                    var moved = Regex.Match(field.Name, @"^<(\w+)>\d+__(\d+)$");
                    if (moved.Success && !FieldLive(field.Name, int.Parse(moved.Groups[2].Value), offset)) continue;
                    Report(moved.Success ? moved.Groups[1].Value : field.Name,
                        [il.Create(OpCodes.Ldarg, body.ThisParameter), il.Create(OpCodes.Ldfld, FieldOn(field, closure))], field.FieldType, true);
                }
            return code;
        }

        foreach (var instruction in body.Instructions.ToList())
        {
            var code = new List<Instruction>();
            if (points.TryGetValue(instruction.Offset, out var point))
            {
                code.AddRange(Snapshot(instruction.Offset));
                if (!IsBrace(point))
                {
                    code.Add(il.Create(OpCodes.Ldloc, frame));
                    code.Add(il.Create(OpCodes.Ldc_I4, point.StartLine));
                    code.Add(il.Create(OpCodes.Call, line));
                }
            }
            if (instruction.OpCode.Code == Code.Ret)
            {
                // An iterator or async method also returns each time it pauses, and it clears its variables when it ends.
                if (!resumable) code.AddRange(Snapshot(instruction.Offset));
                code.Add(il.Create(OpCodes.Ldloc, frame));
                code.Add(il.Create(OpCodes.Call, leave));
            }
            if (code.Count > 0) InsertBefore(il, instruction, code);
        }

        var first = body.Instructions[0];
        if (resumable && !closure!.IsValueType)
        {
            il.InsertBefore(first, il.Create(OpCodes.Ldarg, body.ThisParameter));
            il.InsertBefore(first, il.Create(OpCodes.Call, enterFor));
        }
        else il.InsertBefore(first, il.Create(OpCodes.Call, enter));
        il.InsertBefore(first, il.Create(OpCodes.Stloc, frame));

        body.OptimizeMacros();
        return true;
    }

    // Branches, exception handlers and the debug information all point at instruction objects.
    // So the existing object becomes the first inserted instruction, and a copy of it goes
    // after the inserted code. Everything that pointed at the old instruction now reaches the new code first.
    void InsertBefore(ILProcessor il, Instruction target, List<Instruction> code)
    {
        var copy = Copy(target);
        // Once tracing has stopped, the inserted code is skipped, so the rest of a long run costs little.
        (target.OpCode, target.Operand) = (OpCodes.Ldsfld, off);
        var previous = target;
        foreach (var instruction in code.Prepend(il.Create(OpCodes.Brtrue, copy)).Append(copy))
        {
            il.InsertAfter(previous, instruction);
            previous = instruction;
        }
    }

    static Instruction Copy(Instruction instruction)
    {
        var copy = Instruction.Create(OpCodes.Nop);
        (copy.OpCode, copy.Operand) = (instruction.OpCode, instruction.Operand);
        return copy;
    }

    static IEnumerable<(VariableDefinition Local, string Name, int Start, int End)> NamedLocals(ScopeDebugInformation? scope, MethodBody body)
    {
        if (scope is null) yield break;
        var end = scope.End.IsEndOfMethod ? int.MaxValue : scope.End.Offset;
        foreach (var variable in scope.Variables)
            yield return (body.Variables[variable.Index], variable.Name, scope.Start.Offset, end);
        foreach (var local in scope.Scopes.SelectMany(s => NamedLocals(s, body)))
            yield return local;
    }

    // In a C# debug build, each `{` and `}` has its own mark. Variables are still reported there, but no line.
    bool IsBrace(SequencePoint point) =>
        point.StartLine == point.EndLine && point.EndColumn - point.StartColumn == 1 &&
        source[point.StartLine - 1][point.StartColumn - 1] is '{' or '}';

    static bool IsGenerated(TypeDefinition type) => type.Name.Contains('<');

    static bool IsByRefLike(TypeReference type) =>
        type.Resolve()?.CustomAttributes.Any(a => a.AttributeType.Name == "IsByRefLikeAttribute") == true;

    static TypeReference SelfType(TypeDefinition type)
    {
        if (!type.HasGenericParameters) return type;
        var self = new GenericInstanceType(type);
        foreach (var parameter in type.GenericParameters) self.GenericArguments.Add(parameter);
        return self;
    }

    FieldReference FieldOn(FieldDefinition field, TypeReference owner) =>
        new(field.Name, module.ImportReference(field.FieldType), owner);

    // A field of Hidden<T> declared as T has the type `int` when it is read through Hidden<int>.
    static TypeReference Substitute(TypeReference type, TypeReference owner) => type switch
    {
        GenericParameter { Type: GenericParameterType.Type } p when owner is GenericInstanceType o => o.GenericArguments[p.Position],
        ArrayType a => new ArrayType(Substitute(a.ElementType, owner), a.Rank),
        GenericInstanceType g => Instance(g, owner),
        _ => type,
    };

    static GenericInstanceType Instance(GenericInstanceType type, TypeReference owner)
    {
        var instance = new GenericInstanceType(type.ElementType);
        foreach (var argument in type.GenericArguments) instance.GenericArguments.Add(Substitute(argument, owner));
        return instance;
    }
}
