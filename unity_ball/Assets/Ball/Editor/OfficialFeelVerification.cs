using UnityEngine;

namespace Ball.Editor
{
    public static class OfficialFeelVerification
    {
        public static void Run()
        {
            OfficialInputVerification.Run();
            OfficialJoystickThresholdVerification.Run();
            OfficialNativeSteeringVerification.Run();
            OfficialStickGeometryVerification.Run();
            OfficialVirusCapacityVerification.Run();
            OfficialMovementCadenceVerification.Run();
            OfficialBodyVisualVerification.Run();
            OfficialCameraVerification.Run();
            OfficialFeedCameraVerification.RunIfRequested();
            OfficialArrowVerification.Run();
            GameplayRegression.Verify();
            NetworkVerification.Verify();
            Debug.Log("OFFICIAL_FEEL_VERIFICATION PASS input joystick_threshold native_steering stick_geometry virus_capacity body_visual camera arrow gameplay network");
        }
    }
}
