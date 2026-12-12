using CombatSimulator.Animation;

var policy = new SkillVfxPolicy();
void Check(bool ok)
{
    if (!ok) throw new Exception("Unexpected skill effect policy");
}
foreach (var player in new[] { true, false })
foreach (var mode in new[] { 0, 1, 2 })
{
    Check(!policy.Allow(false, player, mode, true, 0));
    Check(SkillVfxPolicy.UseBasicFeedback(false, player, mode));
    Check(SkillVfxPolicy.UseBasicFeedback(true, player, mode) == (!player && mode != 0));
    Check(policy.Allow(true, player, mode, false, 0) == (player || mode == 0));
}
Check(!policy.Allow(true, false, 2, true, 0));
Check(policy.Allow(true, false, 1, true, 0));
for (int i = 0; i < 500; ++i)
    Check(!policy.Allow(true, false, 1, true, i));
Check(policy.Allow(true, false, 1, true, 500));
policy.Reset();
Check(policy.Allow(true, false, 1, true, 501));
Console.WriteLine("Skill effect policy passed.");
