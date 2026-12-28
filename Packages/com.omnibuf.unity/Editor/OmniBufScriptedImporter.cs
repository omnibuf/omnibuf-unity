#if UNITY_EDITOR
using System.IO;
using OmniBuf;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace OmniBuf.Unity.Editor
{
    /// <summary>
    /// Imports .obuf binary packets into Unity as <see cref="OmniBufAsset"/> objects and validates wire framing on import.
    /// </summary>
    [ScriptedImporter(1, "obuf")]
    public sealed class OmniBufScriptedImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            byte[] payload = File.ReadAllBytes(ctx.assetPath);
            try
            {
                OmniBufDecoder.ValidateMessage(payload);
            }
            catch (OmniBufException ex)
            {
                ctx.LogImportWarning("OmniBuf wire validation failed for " + ctx.assetPath + ": " + ex.Message);
            }

            OmniBufAsset asset = ScriptableObject.CreateInstance<OmniBufAsset>();
            asset.name = Path.GetFileNameWithoutExtension(ctx.assetPath);
            asset.SetBytes(payload);

            ctx.AddObjectToAsset("main", asset);
            ctx.SetMainObject(asset);
        }
    }
}
#endif
