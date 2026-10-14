using UnityEngine;

namespace Ball.Runtime
{
    /// <summary>
    /// Presentation labels and colors for resolved local team slots.
    /// Ownership remains in Ball.Domain; this class only gives a slot a stable
    /// visual identity across the world, leaderboard, and result screen.
    /// </summary>
    public static class TeamPresentation
    {
        private static readonly string[] Names={"翡翠队","珊瑚队","紫晶队","琥珀队","青竹队","赤焰队","星河队","月影队","霜雪队","流光队"};
        private static readonly Color[] Colors={
            new Color(.25f,.87f,.65f),new Color(1,.56f,.32f),new Color(.63f,.51f,.98f),
            new Color(.98f,.78f,.25f),new Color(.28f,.78f,.86f),new Color(.95f,.32f,.35f),
            new Color(.38f,.55f,1f),new Color(.82f,.46f,.9f),new Color(.72f,.88f,.96f),new Color(.92f,.92f,.38f)
        };
        public static string Name(int team) { return Names[((team%Names.Length)+Names.Length)%Names.Length]; }
        public static Color Color(int team) { return Colors[((team%Colors.Length)+Colors.Length)%Colors.Length]; }
    }
}
