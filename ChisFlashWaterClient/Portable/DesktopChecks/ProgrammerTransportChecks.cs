using ChisFlashWaterClient;
using ChisFlashWaterClient.Programmers;

internal static class ProgrammerTransportChecks
{
    internal static void Run(Action<bool, string> check)
    {
        using var device = new WaterDeviceProtocol("offline");
        var gba = new OfficialGbaBus(device);
        var gbc = new OfficialGbcBus(device);
        check(device.Bus is ChisCartTransport && device.Bus.SupportsWaterLinkCommands &&
              !device.Bus.SupportsCameraLiveView, "Default bus");
        check(device.Bus.SupportsGbaEeprom && gba.SupportsAtmel && gba.SupportsDacsWrite, "Chis GBA saves");
        check(gbc.SupportsMbc7Eeprom && gbc.SupportsMbc6FlashWrite, "Chis GBC saves");
        using var offline = new SystemSerialLink(new System.IO.Ports.SerialPort());
        ICartridgeBusTransport water = new ChisCartTransport(offline, null, default, _ => { },
            ProgrammerModules.Choices.OfType<WaterLinkProgrammer>().Single());
        check(water.SupportsGbaEeprom && water.SupportsGbaDacsWrite && water.SupportsWaterLinkCommands &&
              !water.SupportsGbaAtmelFlash && !water.SupportsGbcMbc7Eeprom && !water.SupportsGbcMbc6FlashWrite,
              "WaterLink CDC ROM bus");
        CheckBoards(check);
        CheckModules(check);
        foreach (bool large in new[] { false, true })
        {
            CheckGba(check, large);
            CheckMbc7(check, large ? 512 : 256);
        }
        CheckFlash(check);
    }

    private static void CheckBoards(Action<bool, string> check)
    {
        var flash = new GbFlashProfile();
        var old = new GbXCartV13Profile(new(4, 1, "", false));
        var fast = new GbXCartV14Profile(new(101, 16, "", true), 1_500_000);
        var slow = new GbXCartV14Profile(new(5, 16, "", true), 1_000_000);
        var joey = new JoeyJrProfile();
        var bub = new GameBubProfile();
        check(flash.MaxReadChunk == 4096 && flash.MaxWriteChunk == 2048 && !flash.UsesStreamingWrite &&
              flash.ClampFlashPageToWriteLimit && !flash.AcceptsAck3(0xD3), "GBFlash");
        check(old.MaxRamReadChunk == 64 && old.MaxWriteChunk == 256 && old.UsesStreamingWrite &&
              !old.SupportsCameraClock(4) && old.MaxEepromWriteChunk == 64, "GBxCart legacy");
        check(fast.MaxWriteChunk == 1024 && slow.MaxWriteChunk == 256 && fast.MaxBlockWriteChunk == 256 &&
              fast.UsesStreamingWrite && !fast.ClampFlashPageToWriteLimit && fast.MaxRamReadChunk == 64,
              "GBxCart fast");
        check(fast.AcceptsAck3(0xD3) && !fast.AcceptsAck3(0xD4) && fast.SupportsCameraClock(101), "GBxCart Pro");
        check(joey.UsesStreamingWrite && joey.MaxReadChunk == 8192 && joey.MaxWriteChunk == 2048 &&
              joey.MaxEepromWriteChunk == 64 && joey.AcceptsAck3(0xD3) && !joey.AcceptsAck3(0xC6), "Joey Jr");
        check(bub.MaxReadChunk == 1024 && bub.MaxWriteChunk == 512 && bub.Split64ByteWrites &&
              !bub.UsesStreamingWrite && bub.ClampFlashPageToWriteLimit, "Game Bub");
        foreach (var board in new LkBoardProfile[] { flash, old, fast, joey, bub })
        {
            check(board.AcceptsAck3(0xB7) && board.Split64ByteWrites == (board == bub), board.DisplayName);
            foreach (int size in new[] { 64, 128, 65, 1 })
            {
                byte[] input = Pattern(size);
                List<int> lengths = [];
                List<byte> bytes = [];
                board.Send(input, (data, start, count) =>
                {
                    lengths.Add(count);
                    bytes.AddRange(data.AsSpan(start, count));
                });
                int[] expected = board != bub ? [size] : size switch
                {
                    64 => [63, 1], 128 => [127, 1], _ => [size]
                };
                check(lengths.SequenceEqual(expected) && bytes.SequenceEqual(input), $"{board.DisplayName} {size}");
            }
        }
    }

    private static void CheckModules(Action<bool, string> check)
    {
        static ProgrammerModule? Resolve(string id, string? name = null) =>
            ProgrammerModules.Resolve(@"USB\VID_" + id.Replace(":", "&PID_") + @"\offline", name);

        check(Resolve("0483:5740", "GBA Burner for ChisFlash") == ProgrammerModules.CarbonateFlashGbx, "Carbonate LK mode");
        check(Resolve("0483:5740", "Joey Jr V2") == ProgrammerModules.JoeyJr, "Joey");
        check(Resolve("0483:5740") is null && Resolve("0483:5740", "STM32 CDC") is null, "Generic CDC");
        check(Resolve("1209:B010") == ProgrammerModules.GameBub &&
              ProgrammerModules.GameBub.Protocol == ProgrammerProtocol.Gbx, "Game Bub VID/PID");
        check(ProgrammerModules.Choices.Contains(ProgrammerModules.GameBub) &&
              ProgrammerModules.Choices.Contains(ProgrammerModules.CarbonateFlashGbx), "Manual selection");
        check(Resolve("0483:0721", "GBA Burner for ChisFlash") is BeggarProgrammer, "Beggar");
        check(Resolve("0483:0721", "ChisFlash Carbonate Original") is CarbonateProgrammer native &&
              native != ProgrammerModules.CarbonateFlashGbx, "Carbonate");
        check(Resolve("CAFE:4001&MI_00", "WaterLink") is WaterLinkProgrammer, "WaterLink");
        check(Resolve("16C0:27DD") == ProgrammerModules.GbFlash, "GBFlash");
        check(Resolve("1209:B011") == ProgrammerModules.GbLink &&
              Resolve("2FE3:000A", "GBLink USB") == ProgrammerModules.GbLink, "GB-Link");
        check(Resolve("CAFE:4001&MI_00", "DMG02 Clean CDC") is Dmg02Programmer, "DMG02");
        foreach (byte pcb in new byte[] { 2, 4, 5, 6, 90, 100, 101 })
        {
            bool fast = pcb is 5 or 6 or 101;
            var module = ProgrammerModules.ResolveGbXCartBoard(pcb);
            check(module == (fast ? (GbXCartProgrammer)ProgrammerModules.GbXCartV14 : ProgrammerModules.GbXCartV13)
                  && module.SupportsFastBaud == fast &&
                  module.Profile(new(pcb, 1, "", false), 1_000_000).SupportsCameraClock(pcb) == fast, $"PCB {pcb}");
        }
        check(GbXCartHandshake.MatchesLkName(101, "GBxCart RW Pro") &&
              GbXCartHandshake.MatchesLkName(101, "GBxCart RW") &&
              !GbXCartHandshake.MatchesLkName(101, "GBFlash"), "Pro LK identity");
        check(ProgrammerModules.ResolveGbXCartBoard(3) is null, "Unknown PCB");
    }

    private static byte[] Pattern(int length) =>
        Enumerable.Range(0, length).Select(i => (byte)(0x96 + 73 * i + (i >> 8) * 11)).ToArray();

    private static void Assert(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Unexpected bus transaction");
    }

    private abstract class Model : IChisSaveBus
    {
        public virtual bool TryReadRom(uint address, byte[] data, int timeout) => throw new NotSupportedException();
        public virtual bool TryWriteRom(uint address, byte[] data, int timeout) => throw new NotSupportedException();
        public virtual bool TryWriteGbaNorCommands(ReadOnlySpan<(uint, ushort)> commands, int timeout) =>
            throw new NotSupportedException();
        public virtual bool TryReadRam(uint address, byte[] data, int timeout) => throw new NotSupportedException();
        public virtual bool TryWriteRam(uint address, byte[] data, int timeout) => throw new NotSupportedException();
        public virtual bool TryReadGbc(uint address, byte[] data, int timeout) => throw new NotSupportedException();
        public virtual bool TryWriteGbc(uint address, byte[] data, int timeout) => throw new NotSupportedException();
        public string DescribeLastAckFailure() => "NACK";
    }

    private static void CheckGba(Action<bool, string> check, bool large)
    {
        var model = new GbaEeprom(large);
        byte[] input = Pattern(model.Memory.Length), output = new byte[input.Length];
        int delays = 0;
        var codec = new ChisOfficialSaveCodec(model, delay: ms => delays += ms);
        for (int i = 0; i < input.Length; i += 64)
            codec.WriteGbaEeprom(large, (uint)(i / 8), input[i..(i + 64)]);
        check(model.Memory.SequenceEqual(input), "GBA EEPROM write order");
        check(delays == input.Length / 8 && model.Polls == delays * 2, "GBA EEPROM ready");
        codec.ReadGbaEeprom(large, 0, output);
        check(output.SequenceEqual(input) && model.Requests == input.Length / 4, "GBA EEPROM read order");
        byte[] write = new byte[5 + 2 * (large ? 81 : 73)];
        write[0] = 0xF5;
        var frames = LegacyCommandFraming.BuildFrames(write, false);
        check(frames.Count == 1 && frames[0].Length == (large ? 171 : 155) &&
              LegacyCommandFraming.BuildFrames(write, true).Count > 1, "EEPROM CS1 framing");
        var compatible = new ChisOfficialSaveCodec(model, true);
        bool blocked = false;
        try { compatible.WriteGbaEeprom(large, 0, input); }
        catch (NotSupportedException ex) { blocked = ex.Message.Contains("LK"); }
        check(blocked && model.Requests == input.Length / 4, "Carbonate guard");
        byte[] tail = new byte[8];
        compatible.ReadGbaEeprom(large, (uint)(input.Length / 8 - 1), tail);
        check(tail.SequenceEqual(input[^8..]), "Carbonate read");
    }

    private sealed class GbaEeprom(bool large) : Model
    {
        internal readonly byte[] Memory = new byte[large ? 8192 : 512];
        internal int Requests, Polls;
        private int busy, readOffset = -1;

        public override bool TryWriteRom(uint address, byte[] data, int timeout)
        {
            Assert(address == 0xFFFF80 && readOffset == -1 && busy == 0);
            Requests++;
            int width = large ? 14 : 6;
            int cursor = 0;
            int Take(int n)
            {
                int value = 0;
                while (n-- > 0)
                {
                    Assert(data[cursor] <= 1 && data[cursor + 1] == 0);
                    value = value * 2 + data[cursor];
                    cursor += 2;
                }
                return value;
            }
            int opcode = Take(2), offset = Take(width) * 8;
            Assert(opcode is 2 or 3 && offset < Memory.Length);
            if (opcode == 3) readOffset = offset;
            else
            {
                for (int i = 0; i < 8; i++) Memory[offset + i] = (byte)Take(8);
                busy = 2;
            }
            Assert(Take(1) == 0 && cursor == data.Length);
            byte[] command = [0xF5, 0x80, 0xFF, 0xFF, 0, .. data];
            Assert(LegacyCommandFraming.BuildFrames(command, false).Count == 1);
            return true;
        }

        public override bool TryReadRom(uint address, byte[] data, int timeout)
        {
            Assert(address == 0x1FFFF00);
            Array.Fill(data, (byte)0xFF);
            if (busy > 0)
            {
                Assert(data.Length == 2 && timeout is > 0 and <= 100);
                data[0] = --busy > 0 ? (byte)0xFE : (byte)0xFF;
                Polls++;
            }
            else
            {
                Assert(data.Length == 136 && readOffset >= 0);
                for (int bit = 0; bit < 64; bit++)
                    if ((Memory[readOffset + bit / 8] & (0x80 >> (bit % 8))) == 0)
                        data[8 + 2 * bit] = 0xFE;
                readOffset = -1;
            }
            return true;
        }
    }

    private static void CheckMbc7(Action<bool, string> check, int size)
    {
        var model = new Microwire(size);
        int delays = 0;
        var codec = new ChisOfficialSaveCodec(model, delay: ms => delays += ms);
        byte[] input = Pattern(size), output = new byte[size];
        codec.WriteGbcMbc7Eeprom(0, input);
        check(input.SequenceEqual(model.Memory) && model.Writes == size / 2, "MBC7 big endian");
        check(model is { Enables: 1, Disables: 1, Writable: false, Selected: false }, "EWEN/EWDS");
        check(delays == size / 2 && model.Polls == size, "MBC7 ready");
        codec.ReadGbcMbc7Eeprom(0, output);
        check(output.SequenceEqual(input) && model.Reads == size / 2 && !model.Selected, "MBC7 read");
        model.FailPoll = true;
        bool failed = false;
        try { codec.WriteGbcMbc7Eeprom(2, [0x11, 0x22]); }
        catch (IOException) { failed = true; }
        check(failed && !model.Writable && !model.Selected && model.Disables == 2, "EWDS on error");
    }

    // CS 下降沿提交指令，CLK 上升沿锁存 DI。按独立的引脚状态检查每次单字节传输。
    private sealed class Microwire(int size) : Model
    {
        internal readonly byte[] Memory = new byte[size];
        internal int Enables, Disables, Writes, Reads, Polls;
        internal bool Writable, Selected, FailPoll;
        private int phase, bits, shift, output, busy;
        private byte low;
        private bool sampled;

        public override bool TryWriteGbc(uint address, byte[] data, int timeout)
        {
            Assert(address == 0xA080 && data.Length == 1);
            byte pins = data[0];
            if (pins == 0)
            {
                if (Selected) Finish();
                Selected = false;
                return true;
            }
            if (!Selected)
            {
                Assert(pins == 0x80);
                Selected = true;
                phase = bits = shift = 0;
                return true;
            }
            Assert(busy == 0);
            switch (phase)
            {
                case 0:
                    Assert(pins is 0x80 or 0x82);
                    low = pins;
                    phase++;
                    break;
                case 1:
                    Assert(pins == (low | 0x40));
                    sampled = false;
                    shift = (shift << 1) | ((pins >> 1) & 1);
                    bits++;
                    if (bits == 11 && (shift >> 8) == 6)
                    {
                        int pos = (shift & 255) * 2;
                        output = (Memory[pos] << 8) | Memory[pos + 1];
                    }
                    phase++;
                    break;
                case 2:
                    Assert(pins == low);
                    if (bits > 11 && (shift >> (bits - 3)) == 6) Assert(sampled);
                    phase = 0;
                    break;
            }
            return true;
        }

        private void Finish()
        {
            Assert(phase == 0);
            if (bits == 0) { Assert(busy == 0); return; }
            if (bits == 11 && shift == 0x4C0) { Enables++; Writable = true; return; }
            if (bits == 11 && shift == 0x400) { Disables++; Writable = false; return; }
            Assert(bits == 27);
            if ((shift >> 24) == 6) { Reads++; return; }
            Assert((shift >> 24) == 5 && Writable);
            int pos = ((shift >> 16) & 255) * 2;
            Memory[pos] = (byte)(shift >> 8);
            Memory[pos + 1] = (byte)shift;
            Writes++;
            busy = 2;
        }

        public override bool TryReadGbc(uint address, byte[] data, int timeout)
        {
            Assert(address == 0xA080 && data.Length == 1 && Selected);
            if (busy > 0)
            {
                Assert(phase == 0 && bits == 0 && timeout is > 0 and <= 50);
                Polls++;
                if (FailPoll) { busy = 0; return false; }
                data[0] = --busy == 0 ? (byte)0xFF : (byte)0xFE;
            }
            else
            {
                Assert(phase == 2 && !sampled && bits is >= 12 and <= 27 && (shift >> (bits - 3)) == 6);
                sampled = true;
                data[0] = (byte)(0x80 | ((output >> (27 - bits)) & 1));
            }
            return true;
        }
    }

    private static void CheckFlash(Action<bool, string> check)
    {
        var flash = new Flash();
        var codec = new ChisOfficialSaveCodec(flash, delay: _ => { });
        byte[] page = Pattern(128);
        codec.WriteGbaAtmelSavePage(0xFE80, page);
        check(flash.Writes.Count == 4 && flash.Writes[0] is (0x5555, [0xAA]) &&
              flash.Writes[1] is (0x2AAA, [0x55]) && flash.Writes[2] is (0x5555, [0xA0]), "Atmel unlock");
        check(flash.Writes[3].Address == 0xFE80 && flash.Writes[3].Data.SequenceEqual(page) &&
              flash.RamReads == 2, "Atmel page and ready");
        codec.WriteGbcMbc6FlashBlock(0x4280, page);
        check(flash.GbcWrites == 1 && flash.Block.SequenceEqual(page), "MBC6 block");

        var dacs = new byte[8192];
        Array.Fill(dacs, (byte)255);
        codec.ProgramGbaDacs(0x1F00000, dacs);
        check(flash.Commands.Count == 0 && flash.RomReads == 0, "DACS blank");
        dacs[2] = 0x34;
        dacs[3] = 0x12;
        dacs[^1] = 0x56;
        codec.ProgramGbaDacs(0x1F00000, dacs);
        check(flash.Commands is [(0xF80001, 0x1234), (0xF80FFF, 0x56FF)] && flash.RomReads == 4,
              "DACS address/value/status");
        var session = new DacsSession(codec);
        flash.Status = 0x98;
        bool aborted = false;
        try { GbaDacsSave.Transfer(session, new byte[0x100000]); }
        catch (IOException) { aborted = true; }
        check(aborted && session.Restored && session.Closed, "DACS read mode after program failure");
        foreach (byte error in new byte[] { 0x88, 0x90 })
        {
            flash.Status = error;
            bool failed = false;
            try { codec.ProgramGbaDacs(0x1F00000, dacs); }
            catch (IOException ex) { failed = ex.Message.Contains($"0x{error:X2}"); }
            check(failed, "DACS SR failure");
        }
    }

    private sealed class DacsSession(ChisOfficialSaveCodec codec) : IGbaDacsBus
    {
        public bool SupportsDacsWrite => true;
        internal bool Restored, Closed;
        public byte[] ReadRom(uint address, int length) => length == 4 ? [0xB0, 0, 0x9F, 0] : [0x80, 0];
        public void RomCommands(params (uint Address, ushort Value)[] commands) =>
            Restored = commands is [(0, 0x50), (0, 0xFF)];
        public void BeginDacsWrite() => Restored = false;
        public void ProgramDacs(uint address, byte[] data) => codec.ProgramGbaDacs(address, data);
        public void EndDacsWrite() => Closed = Restored;
    }

    private sealed class Flash : Model
    {
        internal readonly List<(uint Address, byte[] Data)> Writes = [];
        internal readonly List<(uint Address, ushort Value)> Commands = [];
        internal int RamReads, RomReads, GbcWrites;
        internal byte Status = 0x80;
        internal byte[] Block = [];

        public override bool TryWriteRam(uint address, byte[] data, int timeout)
        {
            Writes.Add((address, data));
            return true;
        }

        public override bool TryReadRam(uint address, byte[] data, int timeout)
        {
            Assert(address == 0xFEFF && data.Length == 1 && timeout is > 0 and <= 100);
            data[0] = (byte)(Writes[^1].Data[^1] ^ (RamReads++ == 0 ? 128 : 0));
            return true;
        }

        public override bool TryWriteGbc(uint address, byte[] data, int timeout)
        {
            Assert(address == 0x4280);
            GbcWrites++;
            Block = data;
            return true;
        }

        public override bool TryWriteGbaNorCommands(ReadOnlySpan<(uint, ushort)> commands, int timeout)
        {
            Assert(commands is [(_, 0x10), _, (_, 0x70)] &&
                   commands[0].Item1 == commands[1].Item1 && commands[1].Item1 == commands[2].Item1);
            Commands.Add(commands[1]);
            return true;
        }

        public override bool TryReadRom(uint address, byte[] data, int timeout)
        {
            Assert(address == Commands[^1].Address * 2 && data.Length == 2);
            data[0] = RomReads++ % 2 == 0 ? (byte)0 : Status;
            return true;
        }
    }
}
