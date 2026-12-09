using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;

namespace QuemMuge.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute { }

public sealed class AssertionException : Exception
{
    public AssertionException(string message) : base(message) { }
}

public static class Assert
{
    public static void True(bool condition, string message = "condição falsa")
    {
        if (!condition) throw new AssertionException(message);
    }

    public static void False(bool condition, string message = "condição verdadeira") => True(!condition, message);

    public static void Equal<T>(T expected, T actual, string message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionException($"{message ?? "valores diferentes"}: esperado <{expected}>, obtido <{actual}>");
    }

    public static void Near(float expected, float actual, float tolerance = 1e-3f, string message = null)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new AssertionException($"{message ?? "valores diferentes"}: esperado {expected}, obtido {actual}");
    }

    public static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-3f, string message = null)
    {
        if (expected.DistanceTo(actual) > tolerance)
            throw new AssertionException($"{message ?? "vetores diferentes"}: esperado {expected}, obtido {actual}");
    }

    public static T Throws<T>(Action action, string message = null) where T : Exception
    {
        try
        {
            action();
        }
        catch (T ex)
        {
            return ex;
        }
        throw new AssertionException(message ?? $"esperava exceção {typeof(T).Name}");
    }
}

/// <summary>
/// Executor dos testes automáticos (dentro do motor, sem janela):
/// Godot --headless --path Source res://Tests/TestRunner.tscn [-- --filtro=Nome1,Nome2]
/// Código de saída 0 = todos passaram.
/// Um teste é um método estático [Test] que devolve void ou Task.
/// </summary>
public partial class TestRunner : Node
{
    /// <summary>Nó do teste em curso, para testes que precisam da árvore de cena.</summary>
    public static TestRunner Current { get; private set; }

    public override async void _Ready()
    {
        Current = this;
        string[] filters = OS.GetCmdlineUserArgs()
            .Where(a => a.StartsWith("--filtro="))
            .SelectMany(a => a["--filtro=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries))
            .ToArray();

        var tests = Assembly.GetExecutingAssembly().GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<TestAttribute>() != null)
            .Where(m => filters.Length == 0 || filters.Any(f => $"{m.DeclaringType.Name}.{m.Name}".Contains(f)))
            .OrderBy(m => m.DeclaringType.Name).ThenBy(m => m.Name)
            .ToList();

        int passed = 0;
        var failures = new List<string>();
        var total = Stopwatch.StartNew();
        foreach (var m in tests)
        {
            string name = $"{m.DeclaringType.Name}.{m.Name}";
            var sw = Stopwatch.StartNew();
            try
            {
                object r = m.Invoke(null, null);
                if (r is Task task) await task;
                passed++;
                GD.Print($"  OK    {name} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                failures.Add($"{name}: {inner.Message}");
                GD.PrintErr($"  FALHA {name}: {inner.Message}");
                if (inner is not AssertionException) GD.PrintErr(inner.StackTrace);
            }
        }

        GD.Print($"\n{passed}/{tests.Count} testes passaram em {total.Elapsed.TotalSeconds:0.0} s.");
        foreach (string f in failures) GD.PrintErr($"FALHOU: {f}");
        GetTree().Quit(failures.Count == 0 && tests.Count > 0 ? 0 : 1);
    }
}
