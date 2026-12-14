using System;
using System.Linq;
namespace SystemMarket
{
    internal static class GraphicsCountersTests
    {
        private static void Require(bool yes, string title)
        { if (!yes) throw new InvalidOperationException(title); Console.WriteLine("PASS " + title); }
        private static GraphicsCounterRow Engine(int pid, string physical, int number, string type, double load)
        { return new GraphicsCounterRow("pid_" + pid + "_luid_0x00000000_0x3F97_phys_" + physical + "_eng_" + number + "_engtype_" + type, load); }
        public static void Main()
        {
            var reads = GraphicsCounters.Aggregate(new[] {
                Engine(10,"0",2,"3D",40), Engine(11,"0",2,"3D",35), Engine(10,"0",4,"Copy",55),
                Engine(12,"0",5,"Video Decode",80), Engine(10,"1",2,"3D",0), Engine(11,"1",4,"Copy",Double.NaN)
            }, new[] {
                new GraphicsCounterRow("luid_0x0_0x3f97_phys_0",1073741824),
                new GraphicsCounterRow("luid_0x0_0x3f97_phys_2",0)
            });
            Require(reads.Length == 3, "physical nodes remain separate and zero memory is real");
            Require(reads[0].Busy == 80 && reads[0].Engine == "Video Decode", "different engines are not cumulative");
            Require(reads[1].Busy == 0 && !reads[1].Dedicated.HasValue && !reads[2].Busy.HasValue && reads[2].Dedicated == 0,
                "missing and measured 0 do not collapse");
            Require(GraphicsCounters.Bytes(reads[0].Dedicated) == "1.00 GiB", "memory unit remains bytes");
            var concurrent = GraphicsCounters.Aggregate(new[] { Engine(1,"0",2,"3D",45), Engine(2,"0",2,"3D",50), Engine(1,"0",3,"Video",70) }, new GraphicsCounterRow[0]);
            Require(concurrent.Single().Busy == 95, "same engine sums process usage before selecting the max");
            var saturated = GraphicsCounters.Aggregate(new[] { Engine(1,"0",2,"3D",60), Engine(2,"0",2,"3D",62) }, new GraphicsCounterRow[0]);
            Require(saturated.Single().Busy == 100, "percentage stays within 100");
        }
    }
}
