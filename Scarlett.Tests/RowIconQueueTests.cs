using Scarlett.Services.Library;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public class RowIconQueueTests
    {
        private static List<string> TakeAll(RowIconQueue<string> queue)
        {
            var taken = new List<string>();
            while (queue.TryTake(out var item)) taken.Add(item);
            return taken;
        }

        [Fact]
        public void One_lists_icons_are_read_from_its_top()
        {
            var queue = new RowIconQueue<string>();
            var list = new object();
            foreach (var item in new[] { "a", "b", "c" }) queue.Add(list, item);
            Assert.Equal(new[] { "a", "b", "c" }, TakeAll(queue));
            Assert.Equal(0, queue.Count);
        }

        [Fact]
        public void The_list_opened_last_goes_first()
        {
            var queue = new RowIconQueue<string>();
            object under = new(), over = new();
            queue.Add(under, "u1");
            queue.Add(under, "u2");
            queue.Add(over, "o1");
            queue.Add(over, "o2");
            Assert.Equal(new[] { "o1", "o2", "u1", "u2" }, TakeAll(queue));
        }

        [Fact]
        public void A_closed_lists_reads_are_dropped_and_given_back()
        {
            var queue = new RowIconQueue<string>();
            object under = new(), over = new();
            queue.Add(under, "u1");
            queue.Add(over, "o1");
            queue.Add(under, "u2"); // asked again after the other: its own batch, now first
            queue.Add(over, "o2");
            Assert.Equal(new[] { "u1", "u2" }, queue.Drop(under));
            Assert.Equal(new[] { "o2", "o1" }, TakeAll(queue));
            Assert.Empty(queue.Drop(under));
        }
    }
}
