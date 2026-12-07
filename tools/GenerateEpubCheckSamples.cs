#:project ../src/NovelEpub.Core/NovelEpub.Core.csproj
#:property PublishAot=false

using System.Diagnostics;
using System.Text;
using NovelEpub.Core.Epub;
using NovelEpub.Core.Models;

if (args.Length == 3 && args[0] == "--measure")
{
    using var process = Process.GetCurrentProcess();
    long workingSet = process.WorkingSet64;
    long firstAllocation = GC.GetTotalAllocatedBytes(precise: true);
    var initialCpu = process.TotalProcessorTime;
    var clock = Stopwatch.StartNew();
    var measured = await new EpubConverter().ConvertAsync(new(args[1], args[2]));
    clock.Stop();
    long allocated = GC.GetTotalAllocatedBytes(precise: true) - firstAllocation;
    process.Refresh();
    if (measured.Status != ConversionStatus.Succeeded)
    {
        Console.Error.WriteLine(measured.Error);
        return 1;
    }
    Console.WriteLine($"input={measured.InputBytes} output={measured.OutputBytes} parts={measured.PartCount} " +
        $"elapsed={clock.Elapsed.TotalMilliseconds:F0}ms cpu={(process.TotalProcessorTime - initialCpu).TotalMilliseconds:F0}ms " +
        $"startWorkingSet={workingSet} peakWorkingSet={process.PeakWorkingSet64} " +
        $"privateBytes={process.PrivateMemorySize64} gcAllocated={allocated}");
    Console.WriteLine(measured.OutputPath);
    return 0;
}

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: dotnet run --file tools/GenerateEpubCheckSamples.cs -- <sample-directory>");
    Console.Error.WriteLine("Measure: dotnet run --file tools/GenerateEpubCheckSamples.cs -- --measure <input.txt> <output-directory>");
    return 2;
}

string directory = Path.GetFullPath(args[0]);
Directory.CreateDirectory(directory);
string minimal = Path.Combine(directory, "minimal.txt");
string large = Path.Combine(directory, "large-20MiB.txt");
var utf8 = new UTF8Encoding(false, true);
await using (var file = new FileStream(minimal, FileMode.CreateNew, FileAccess.Write))
{
    await using var writer = new StreamWriter(file, utf8);
    await writer.WriteAsync("프롤로그\n십육주, 위국.\n\n장터에는 사람과 고양이가 있었다. <&> 漢字 😀\n");
}

using (var file = new FileStream(large, FileMode.CreateNew, FileAccess.Write))
using (var writer = new StreamWriter(file, utf8) { NewLine = "\n" })
{
    const int minimumBytes = 20 * 1024 * 1024;
    const int paragraphsPerChapter = 800;
    string scene = string.Concat(Enumerable.Repeat("산길을 지난 일행은 마을에 도착했다. 비가 멎었다. ", 8));
    long bytes = 0;
    for (int i = 0; bytes < minimumBytes; i++)
    {
        if (i % paragraphsPerChapter == 0)
        {
            string heading = $"{i / paragraphsPerChapter + 1}화: 마을에 도착하다";
            writer.WriteLine(heading);
            bytes += utf8.GetByteCount(heading) + 1;
        }
        string paragraph = $"{scene} {i + 1} <&> 漢字";
        writer.WriteLine(paragraph);
        writer.WriteLine();
        bytes += utf8.GetByteCount(paragraph) + 2;
    }
}

var converter = new EpubConverter();
foreach (string input in new[] { minimal, large })
{
    var time = Stopwatch.StartNew();
    var result = await converter.ConvertAsync(new(input, directory));
    if (result.Status != ConversionStatus.Succeeded)
    {
        Console.Error.WriteLine($"{Path.GetFileName(input)}: {result.Error}");
        return 1;
    }
    Console.WriteLine($"{result.OutputPath}\t{result.InputBytes} bytes in\t{result.OutputBytes} bytes out\t" +
        $"{result.PartCount} parts\t{result.ChapterCount} chapters\t{time.Elapsed.TotalSeconds:F3} s");
}
return 0;
