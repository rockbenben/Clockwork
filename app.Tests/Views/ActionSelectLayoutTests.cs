using System.Drawing;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

public class ActionSelectLayoutTests
{
    [Theory] [InlineData(1d)] [InlineData(1.25)] [InlineData(1.5)] [InlineData(2d)]
    public void Manual_dips_use_the_selected_work_area_origin_and_current_monitor_scale(double dpi)
    {
        var request=ActionSelectTests.Request() with{Location="Manual",MaxSize="20,30,520,350",KeepPosition="0"};var work=new Rectangle(-1920,-100,1920,1080);
        var plan=ActionSelectLayout.Build(request,null,work,dpi,dpi,560,420);Assert.Equal(new Point(work.Left+(int)Math.Round(20*dpi),work.Top+(int)Math.Round(30*dpi)),plan.ManualPosition);
        Assert.Equal(500,plan.Width);Assert.Equal(320,plan.Height);Assert.True(plan.MaxWidth*dpi<work.Width);Assert.True(plan.MaxHeight*dpi<work.Height);
    }
    [Theory] [InlineData("0",560,420)] [InlineData("1",700,420)] [InlineData("2",700,420)] [InlineData("3",560,420)] [InlineData("4",560,420)]
    [InlineData("5",700,500)] [InlineData("6",700,500)] [InlineData("7",700,500)] [InlineData("8",700,500)]
    public void Remembered_sizes_follow_each_mode_and_remain_logical_dips(string mode,double width,double height)
    {
        var plan=ActionSelectLayout.Build(ActionSelectTests.Request() with{KeepPosition=mode},new(-1000,20,700,500),new(-1920,0,1920,1080),1.5,1.5,560,420);
        Assert.Equal(width,plan.Width);Assert.Equal(height,plan.Height);
    }
    [Fact]
    public void Fixed_dimensions_override_memory_and_caps_apply_to_manual_and_saved_sizes()
    {
        var work=new Rectangle(0,0,1366,696);var previous=new ActionSelectPlacement(9000,9000,2000,1000);
        var plan=ActionSelectLayout.Build(ActionSelectTests.Request() with{MaxSize="!50%,80%",KeepPosition="6"},previous,work,1.5,1.5,560,420);
        Assert.Equal(1366d/1.5*.5,plan.Width,6);Assert.Equal(696d/1.5*.8,plan.Height,6);
        Assert.Equal(plan.MaxWidth,plan.MinWidth);Assert.Equal(plan.MaxHeight,plan.MinHeight);
        var manual=ActionSelectLayout.Build(ActionSelectTests.Request() with{Location="Manual",MaxSize="-10,-20,9000,9000",KeepPosition="0"},null,work,1.5,1.5,560,420);
        Assert.True(manual.Width*1.5<work.Width);Assert.True(manual.Height*1.5<work.Height);
    }
    [Fact]
    public void Dpi_reflow_keeps_current_user_size_instead_of_reapplying_manual_or_old_dimensions()
    {
        var request=ActionSelectTests.Request() with{Location="Manual",MaxSize="0,0,600,400",KeepPosition="6"};
        var plan=ActionSelectLayout.Build(request,new(0,0,900,600),new(0,0,1920,1080),1.5,1.5,650,450,restore:false);Assert.Equal(650,plan.Width);Assert.Equal(450,plan.Height);
    }
    [Theory] [InlineData(-10000,-10000,-1920,0)] [InlineData(10000,10000,-560,660)] [InlineData(-1500,200,-1500,200)]
    public void Offscreen_physical_origins_are_clamped_to_the_nearest_selected_work_area(int x,int y,int expectedX,int expectedY)
        =>Assert.Equal(new Point(expectedX,expectedY),ActionSelectLayout.Clamp(new(x,y),new(-1920,0,1920,1080),560,420));
    [Fact]
    public void Tiny_work_areas_lower_both_minima_and_caps_instead_of_forcing_a_window_larger_than_the_monitor()
    {
        var plan=ActionSelectLayout.Build(ActionSelectTests.Request(),null,new(0,0,240,160),1.5,1.5,560,420);
        Assert.True(plan.MinWidth<280);Assert.True(plan.MinHeight<260);Assert.True(plan.Width*1.5<=240);Assert.True(plan.Height*1.5<=160);
    }
}
