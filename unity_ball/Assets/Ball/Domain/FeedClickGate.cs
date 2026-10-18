using System;
namespace Ball.Domain
{
    // Main SceneMgr::FeedType(type=0), c0af4..c0b38. A counter window,
    // not a sliding-window/token-bucket replacement. Rejected quota attempts
    // still advance the strict 60ms deadline, as the original instructions do.
    public sealed class FeedClickGate
    {
        private long next,window;private int count;
        public FeedClickGate(long initialWindowMilliseconds=0)
        { if(initialWindowMilliseconds<0)throw new ArgumentOutOfRangeException(nameof(initialWindowMilliseconds));window=initialWindowMilliseconds; }
        public bool TrySelect(long now)
        {
            if(now<0||now>long.MaxValue-60||now<=next)return false;
            next=now+60;
            if(count>=10){if(now-window<1000)return false;count=0;window=now;}
            count++;return true;
        }
    }
}
