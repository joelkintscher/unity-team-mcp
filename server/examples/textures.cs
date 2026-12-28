// Change the import settings of many textures at once
var folder = "Assets/Examples";
var changed = new List<string>();
AssetDatabase.StartAssetEditing(); // Imports everything together at the end.
try
{
    foreach (var path in AssetDatabase.FindAssets("t:Texture2D", new[] { folder }).Select(AssetDatabase.GUIDToAssetPath).Distinct())
    {
        if (!(AssetImporter.GetAtPath(path) is TextureImporter importer)) continue;
        importer.mipmapEnabled = true;
        importer.streamingMipmaps = true;
        importer.sRGBTexture = !path.Contains("_Mask"); // Masks and other data are linear.
        if (path.Contains("_Normal")) importer.textureType = TextureImporterType.NormalMap;
        importer.maxTextureSize = 2048;
        importer.textureCompression = TextureImporterCompression.CompressedHQ;
        var android = importer.GetPlatformTextureSettings("Android");
        android.overridden = true;
        android.maxTextureSize = 1024;
        importer.SetPlatformTextureSettings(android);
        importer.SaveAndReimport();
        changed.Add(path);
    }
}
finally
{
    AssetDatabase.StopAssetEditing();
}
return changed;
