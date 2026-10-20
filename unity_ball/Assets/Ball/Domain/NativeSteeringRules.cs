using System;

namespace Ball.Domain
{
    public static partial class NativeSteeringRules
    {
        public const int Scale=1048576, PowerStep=10485, RawPowerAbsent=-1;
        public static bool IsValidPair(int way,int power) { return way>=0&&way<=360&&power>=0&&power<=100; }
        public static bool IsValidPowerRaw(int power)
        { return power==RawPowerAbsent||(power>=0&&power<=100*PowerStep&&power%PowerStep==0); }
        public static int GetPowerRaw(int power)
        {
            if(power<0||power>100)throw new ArgumentOutOfRangeException("power");
            return power*PowerStep;
        }
        public static V2 DecodeDirection(int way,int power)
        {
            if(!IsValidPair(way,power))throw new ArgumentOutOfRangeException("way", "Invalid native steering pair");
            long raw=GetPowerRaw(power);
            return new V2(((long)CosRaw[way]*raw>>20)/(float)Scale, (-(long)SinRaw[way]*raw>>20)/(float)Scale);
        }
        public static void ValidateCommand(PlayerCommand command)
        {
            if(!command.HasNativeSteering)
            {
                if(command.NativeWay!=0||command.NativePower!=0)throw new ArgumentException("Absent native steering has nonzero fields");
                return;
            }
            if(command.KeepLastDirection||!IsValidPair(command.NativeWay,command.NativePower))
                throw new ArgumentException("Invalid native steering command");
            V2 decoded=DecodeDirection(command.NativeWay,command.NativePower);
            if(BitConverter.SingleToInt32Bits(decoded.X)!=BitConverter.SingleToInt32Bits(command.Direction.X)||
                BitConverter.SingleToInt32Bits(decoded.Y)!=BitConverter.SingleToInt32Bits(command.Direction.Y))
                throw new ArgumentException("Native steering direction differs from its pair");
        }
    }
}
