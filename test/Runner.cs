using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;

namespace SpicaUpdater.Tests
{
    [AttributeUsage(AttributeTargets.Method)]
    class TestAttribute : Attribute { }

    static class Check
    {
        public static void True(bool ok, string what)
        {
            if (!ok) throw new Exception("不成立：" + what);
        }

        public static void Eq<T>(T expected, T actual, string what)
        {
            if (!object.Equals(expected, actual)) throw new Exception(what + "：應該是 " + expected + "，實際是 " + actual);
        }

        public static void Throws<T>(Action act, string what) where T : Exception
        {
            try { act(); }
            catch (T) { return; }
            throw new Exception(what + "：應該丟 " + typeof(T).Name);
        }
    }

    static class Runner
    {
        static int Main(string[] args)
        {
            // 測行程相關的東西時，把自己複製一份當假的別人
            if (args.Length == 2 && args[0] == "--fake-window")
            {
                SystemTests.FakeWindow(args[1]);
                return 0;
            }
            Console.OutputEncoding = new UTF8Encoding(false);
            var tests = Assembly.GetExecutingAssembly().GetTypes()
                .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                .Where(m => m.GetCustomAttribute<TestAttribute>() != null)
                .Where(m => args.Length == 0 || (m.DeclaringType.Name + "." + m.Name).Contains(args[0]))
                .OrderBy(m => m.DeclaringType.Name).ThenBy(m => m.MetadataToken).ToList();
            int failed = 0;
            var total = Stopwatch.StartNew();
            try
            {
                foreach (var m in tests)
                {
                    var one = Stopwatch.StartNew();
                    try { m.Invoke(null, null); }
                    catch (TargetInvocationException e)
                    {
                        failed++;
                        Console.WriteLine("失敗 " + m.DeclaringType.Name + "." + m.Name + "\n  " + e.InnerException);
                    }
                    if (one.ElapsedMilliseconds > 2000) Console.WriteLine("慢 " + m.Name + " " + one.ElapsedMilliseconds + " ms");
                }
            }
            finally { Sandbox.Clean(); }
            Console.WriteLine("通過 " + (tests.Count - failed) + " / " + tests.Count + "，花了 " + total.Elapsed.TotalSeconds.ToString("0.0") + " 秒");
            return failed == 0 && tests.Count > 0 ? 0 : 1;
        }
    }
}
