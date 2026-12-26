using System.Reflection;
using System.Runtime.Versioning;

// 沒有這行，.NET 會用舊版相容行為（TLS、長路徑）
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("斯碧卡更新器")]
[assembly: AssemblyVersion("1.0.0.0")]
