using System.Text;
using UnityEngine;

namespace Ball.Runtime
{
    public sealed partial class WorldRenderer
    {
        private int visibleNameCount, requestedNameCount=-1;
        private bool buildingNames,namesDisposed;
        private readonly string[] requestedNames=new string[MaxVisibleNames];
        private readonly StringBuilder nameCharacters=new StringBuilder(512);
        private string requestedCharacters=string.Empty;
        // Reference-screen cap: ordinary cells retain their exact diameter
        // scaling, while giant cells cannot fill the view with their label.
        private const float MaximumNameReferenceSize=42f,NameReferenceHeight=900f;

        private float NameWorldSize(float radius)
        {return Mathf.Min(radius*2*NameScreenRatio,2*Camera.orthographicSize*MaximumNameReferenceSize/NameReferenceHeight);}

        private void RequestVisibleNameCharacters()
        {
            bool changed=requestedNameCount!=visibleNameCount;
            for(int n=0;n<visibleNameCount;n++)
            {
                string text=nameText[visibleNameSlots[n]];
                if(requestedNames[n]!=text){requestedNames[n]=text;changed=true;}
            }
            if(changed)
            {
                requestedNameCount=visibleNameCount;nameCharacters.Length=0;
                for(int n=0;n<visibleNameCount;n++)nameCharacters.Append(requestedNames[n]);
                requestedCharacters=nameCharacters.ToString();
            }
            // Unity retains dynamic glyphs used in the previous frame only.
            // Request unchanged visible text too, as one cached batch before
            // reading any UVs. This adds no per-frame string allocations.
            if(requestedCharacters.Length>0)nameFont.RequestCharactersInTexture(requestedCharacters,NameFontSize,FontStyle.Normal);
        }
        private void OnNameTextureRebuilt(Font changed)
        {
            if(namesDisposed||changed!=nameFont||buildingNames)return;
            // UI can rebuild the shared atlas after WorldRenderer.Render.
            // Refresh existing mesh UVs immediately, before the camera draws.
            RefreshNameMesh(false);
        }
        private void RefreshNameMesh(bool requestCharacters)
        {
            if(namesDisposed||nameFont==null||nameMesh==null||nameMaterial==null||buildingNames)return;
            buildingNames=true;
            try
            {
                if(requestCharacters)RequestVisibleNameCharacters();
                if(nameFont.material!=null)nameMaterial.mainTexture=nameFont.material.mainTexture;
                ClearNameMesh();
                for(int n=0;n<visibleNameCount;n++)
                {
                    int i=visibleNameSlots[n];
                    float worldSize=NameWorldSize(radii[i]);
                    AddName(nameText[i],positions[i],worldSize,visibleNameColors[n],bodyDepths[i],visibleNamePrefixes[n]);
                }
                CommitNames();
            }
            finally {buildingNames=false;}
        }
    }
}
