// GameVersionSync.cs

using DFIR.Core.Sim;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

sealed class GameVersionSync : IPreprocessBuildWithReport
{

    const string CompanyName = "DefaultCompany", ProductName = "DareFightingICEReborn";

    public int callbackOrder => 0;

    public void OnPreprocessBuild(BuildReport report)
    {
        if (PlayerSettings.companyName != CompanyName || PlayerSettings.productName != ProductName)
            throw new BuildFailedException(
                $"Company/Product Name is '{PlayerSettings.companyName}/{PlayerSettings.productName}', expected '{CompanyName}/{ProductName}'. " +
                "They are part of Application.persistentDataPath: renaming orphans saved replays, profiles and study data. " +
                "If the rename is intended, migrate the old data folder and update GameVersionSync.");
        if (PlayerSettings.bundleVersion != FightGame.DFIRVersion)
            PlayerSettings.bundleVersion = FightGame.DFIRVersion;
    }
}
