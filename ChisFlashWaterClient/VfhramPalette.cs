/* VFHRAM 默认配色索引沿用固件的 SameBoy 查找表。
 * MIT License
 * 
 * Copyright (c) 2015-2023 Lior Halphon
 * 
 * Permission is hereby granted, free of charge, to any person obtaining a copy
 * of this software and associated documentation files (the "Software"), to deal
 * in the Software without restriction, including without limitation the rights
 * to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
 * copies of the Software, and to permit persons to whom the Software is
 * furnished to do so, subject to the following conditions:
 * 
 * The above copyright notice and this permission notice shall be included in all
 * copies or substantial portions of the Software.
 * 
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
 * IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
 * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
 * AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
 * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
 * OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
 * SOFTWARE.
 */
namespace ChisFlashWaterClient;

internal static class VfhramPalette
{
    private static ReadOnlySpan<byte> Checks => [0,136,22,54,209,219,242,60,140,146,61,92,88,201,62,112,29,89,105,25,53,168,20,170,117,149,153,52,111,21,255,151,75,144,23,16,57,247,246,162,73,78,67,104,224,139,240,206,12,41,232,183,134,154,82,1,157,113,156,189,93,109,103,63,107,179,70,40,165,198,211,39,97,24,102,106,191,13,244,179,70,40,165,198,211,39,97,24,102,106,191,13,244,179];
    private static ReadOnlySpan<byte> Indices => [0,4,5,35,34,3,31,15,10,5,19,36,7,37,30,44,21,32,31,20,5,33,13,14,5,29,5,18,9,3,2,26,25,25,41,42,26,45,42,45,36,38,26,42,30,41,34,34,5,42,6,5,33,25,42,42,40,2,16,25,42,42,5,0,39,36,22,25,6,32,12,36,11,39,18,39,24,31,50,17,46,6,27,0,47,41,41,0,0,19,34,23,18,29];
    private static ReadOnlySpan<byte> Letters => [66,69,70,65,65,82,66,69,75,69,75,32,82,45,85,82,65,82,32,73,78,65,73,76,73,67,69,32,82];

    internal static byte Default(ReadOnlySpan<byte> header)
    {
        if (header[0x17] != 1 && !(header[0x17] == 0x33 && header[0x10] == '0' && header[0x11] == '1')) return 0;
        byte sum = 0;
        foreach (byte value in header[..16]) sum = unchecked((byte)(sum + value));
        for (int i = 0; i < Checks.Length; i++)
            if (Checks[i] == sum && (i < 65 || Letters[i - 65] == header[3])) return Indices[i];
        return 0;
    }
}
