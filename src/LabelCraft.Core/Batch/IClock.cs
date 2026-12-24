using System;

namespace LabelCraft.Core.Batch
{
    public interface IClock
    {
        DateTime Now { get; }
    }

    public sealed class SystemClock : IClock
    {
        public static readonly SystemClock Instance = new SystemClock();
        public DateTime Now => DateTime.Now;
    }
}
