using CaorenCup.Contracts;
using CaorenCup.Features.InGameMenu;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomMenuWarmupTests
{
    [Fact]
    public void Random_warmup_loads_a_preview_once_and_spaces_four_steps_before_common_work()
    {
        var queue = new ModeMenuWarmupTests.ControlledQueue();
        var previews = 0;
        var commonRan = false;
        var warmer = new ModeMenuWarmup(_ => [() => commonRan = true], queue.Schedule);
        RandomPlayerView? ReadPreview()
        {
            previews++;
            var card = new RandomBuffView("preview", "D-1", "预览", "D", "资源", "补充弹药", "回复 2 发弹药。", 1, 1, 0);
            return new(1, 1, 4, true, true, true, "", [card], [card]);
        }

        var session = new MenuWarmupSession("random", "match-a");
        warmer.Tick(session, 0, ReadPreview);
        var now = 1d;
        for (var i = 0; i < 4; i++, now += 1)
        {
            warmer.Tick(session, now, ReadPreview);
            warmer.Tick(session, now + .1, ReadPreview);
            Assert.Single(queue.Pending);
            queue.FinishOne();
            warmer.Tick(session, now + .15, ReadPreview);
            Assert.Empty(queue.Pending);
            Assert.False(commonRan);
        }

        warmer.Tick(session, now, ReadPreview);
        queue.FinishOne();
        warmer.Tick(session, now + 1, ReadPreview);
        Assert.True(commonRan);
        Assert.Empty(queue.Pending);
        Assert.Equal(1, previews);
    }
}
