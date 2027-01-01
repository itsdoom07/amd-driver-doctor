using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;

namespace AmdDriverDoctor.Tests
{
    public sealed class CheckFailed : Exception
    {
        public CheckFailed(string message) : base(message)
        {
        }
    }

    public static class Check
    {
        public static void True(bool condition, string what)
        {
            if (!condition) throw new CheckFailed("Expected: " + what);
        }

        public static void False(bool condition, string what)
        {
            if (condition) throw new CheckFailed("Did not expect: " + what);
        }

        public static void Equal<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new CheckFailed(what + ": expected <" + expected + "> but got <" + actual + ">");
        }

        public static void Contains(string part, string text, string what)
        {
            if (text == null || text.IndexOf(part, StringComparison.Ordinal) < 0)
                throw new CheckFailed(what + ": <" + part + "> is missing from <" + text + ">");
        }

        public static void Lacks(string part, string text, string what)
        {
            if (text != null && text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)
                throw new CheckFailed(what + ": <" + part + "> should not appear");
        }

        public static T Throws<T>(Action action, string what) where T : Exception
        {
            try
            {
                action();
            }
            catch (T expected)
            {
                return expected;
            }
            throw new CheckFailed(what + ": expected " + typeof(T).Name);
        }
    }

    /// <summary>Runs every public static parameterless method of the classes named *Tests.</summary>
    public static class TestRunner
    {
        [STAThread]
        public static int Main(string[] args)
        {
            string filter = args.Length > 0 ? args[0] : "";
            int passed = 0;
            List<string> failures = new List<string>();
            Stopwatch clock = Stopwatch.StartNew();

            foreach (Type type in Assembly.GetExecutingAssembly().GetTypes())
            {
                if (!type.Name.EndsWith("Tests", StringComparison.Ordinal)) continue;
                foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (method.GetParameters().Length != 0 || method.ReturnType != typeof(void)) continue;
                    string name = type.Name + "." + method.Name;
                    if (name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    try
                    {
                        method.Invoke(null, null);
                        passed++;
                    }
                    catch (TargetInvocationException error)
                    {
                        Exception cause = error.InnerException;
                        failures.Add(name + Environment.NewLine + "    " +
                                     (cause is CheckFailed ? cause.Message : cause.ToString()));
                    }
                }
            }

            foreach (string failure in failures) Console.WriteLine("FAIL " + failure);
            Console.WriteLine(passed + " passed, " + failures.Count + " failed in " + clock.ElapsedMilliseconds + " ms");
            return failures.Count == 0 && passed > 0 ? 0 : 1;
        }
    }
}
