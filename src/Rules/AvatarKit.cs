using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Models.Encounters;
using static WillOfTheSpire.Rules.DrillCard;

namespace WillOfTheSpire.Rules;

internal sealed record AvatarKit(Avatar Id, DrillCard Attack, DrillCard Skill, DrillCard Special,
    string Name, string Relic, string Trait, string English)
{
    private static readonly AvatarKit[] Kits =
    [
        new(Avatar.CeremonialBeast, Stamp, Brake, Charge, "仪式兽", "踏地铜环", "第二张攻击追加临力和易伤", "Second attack gains STR and Vulnerable"),
        new(Avatar.TheKin, Chorus, Substitute, Enlist, "族群", "接续祭词", "首次死亡使下轮能量 +1", "First death grants +1 Energy next round"),
        new(Avatar.Vantom, Peel, Glide, Shed, "幻影", "折光膜", "首张滑面施加减伤薄膜", "First Glide adds a barrier"),
        new(Avatar.LagavulinMatriarch, Awaken, Curl, Dream, "乐加维林主母", "浅眠", "只打技能使下轮多 1 能量和 1 抽", "Skills only: +1 Energy and draw next round"),
        new(Avatar.SoulFysh, Hum, Float, Ebb, "灵鱼", "潮汐眼", "首次低鸣附加攻击后塞牌", "First Hum adds Dazed on attack"),
        new(Avatar.WaterfallGiant, Surge, Seal, Vent, "瀑布巨人", "泄压阀", "封阀积压，喷涌释放压力", "Seal stores pressure, Surge releases it"),
        new(Avatar.KnowledgeDemon, Clause, Errata, Sign, "知识恶魔", "批注", "首次消耗使下一张技能减 1 费", "First exhaust discounts next Skill"),
        new(Avatar.TheInsatiable, Hunger, Sand, Sink, "饕餮", "空腹", "首次消耗基础牌时抽 1 张", "Draw on first basic exhaust"),
        new(Avatar.KaiserCrab, Claw, Armor, Swap, "帝王蟹", "双铰链", "前两次指定不同怪物时获得增益", "Alternate targets for bonuses"),
        new(Avatar.Queen, Order, Honor, Edict, "女王", "王印", "首张授勋指定近卫", "First Honor marks a guard"),
        new(Avatar.TestSubject, Overload, Grow, Revert, "实验体", "培养皿", "首张单怪牌按轮次追加效果", "First target cycles STR, Block and healing"),
        new(Avatar.Aeonglass, Etch, Delay, Swing, "永恒沙漏", "逆流刻度", "首张刻痕使目标下轮临力 +2", "First Etch adds 2 temporary STR next round")
    ];

    public static AvatarKit For(Avatar id) => Kits.Single(k => k.Id == id);
    public static bool Basic(DrillCard card) => Kits.Any(k => k.Attack == card.Base() || k.Skill == card.Base());

    public static Region RegionOf(ActModel act) => act switch
    {
        Overgrowth => Region.Overgrowth, Underdocks => Region.Underdocks,
        Hive => Region.Hive, Glory => Region.Glory,
        _ => throw new NotSupportedException("Unknown act")
    };

    public static Avatar Boss(EncounterModel? boss) => boss switch
    {
        CeremonialBeastBoss => Avatar.CeremonialBeast, TheKinBoss => Avatar.TheKin,
        VantomBoss => Avatar.Vantom, LagavulinMatriarchBoss => Avatar.LagavulinMatriarch,
        SoulFyshBoss => Avatar.SoulFysh, WaterfallGiantBoss => Avatar.WaterfallGiant,
        KnowledgeDemonBoss => Avatar.KnowledgeDemon, TheInsatiableBoss => Avatar.TheInsatiable,
        KaiserCrabBoss => Avatar.KaiserCrab, QueenBoss => Avatar.Queen,
        TestSubjectBoss => Avatar.TestSubject, AeonglassBoss => Avatar.Aeonglass,
        _ => throw new NotSupportedException("Unknown boss")
    };

    public DrillCard[] Inherit(Region region, Avatar? old, IReadOnlyList<DrillCard> previous, int[] selected)
    {
        var kit = old is Avatar avatar ? For(avatar) : null;
        var basis = previous.Select(c => new Card(
            c.Base() == kit?.Attack ? CardKind.Curse : c.Base() == kit?.Skill ? CardKind.Blessing :
            c.Base() == kit?.Special ? CardKind.Signature : CardKind.Common,
            old, c.Base().ToString(), c.Upgraded())).ToArray();
        return Chapter.BuildDeck(region, Id, basis, selected).Select(c =>
        {
            var id = c.Kind switch
            {
                CardKind.Curse => Attack, CardKind.Blessing => Skill,
                CardKind.Signature when c.Key == "signature" => Special,
                _ => Enum.Parse<DrillCard>(c.Key)
            };
            return c.Upgraded ? id.Plus() : id;
        }).ToArray();
    }
}
