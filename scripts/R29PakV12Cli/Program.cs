using System.Security.Cryptography;
using VHWuWa.Infrastructure;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: R29PakV12Cli <input-v11.pak> <output-v12.pak>");
    return 2;
}
var input = Path.GetFullPath(args[0]);
var output = Path.GetFullPath(args[1]);
PakV12Converter.ConvertV11ToV12(input, output);
if (!PakV12Converter.TryVerifyV12(output, out var error))
{
    Console.Error.WriteLine("V12_VERIFY_FAIL: " + error);
    return 3;
}
using var fs = File.OpenRead(output);
var sha = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
Console.WriteLine($"V12_VERIFY_PASS bytes={new FileInfo(output).Length} sha256={sha}");
return 0;
