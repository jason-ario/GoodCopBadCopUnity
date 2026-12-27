"""Assemble the standalone Pipeline shoot using the existing short's rig and runtime capture."""
from pathlib import Path
import sys
here=Path(__file__).resolve().parent
src=(here.parent/'SecondSuspect/CheckpointTake.cs').read_text()
def replace(a,b,content=''):
    global src
    start=src.index(a)
    src=src[:start]+content+src[src.index(b,start):]
replace("        arms=new Actor","        var warm=Node")
replace("        var shader=ShaderUtil","        stage.SetActive(true);","        ShaderUtil.allowAsyncCompilation=false;\n")
replace("    Transform torch,","    MeshRenderer faceSurface;")
replace("    Transform bottle;","    GameObject chair,partnerChair;")
src=src.replace("    Light uv,key,gateLight;","    Light key,gateLight;").replace("    Material prints,injury;","").replace(",partner,arms",",partner")
replace('    void HoldBottle','    static MainSceneLifetimeScope Scope', (here/'TwoTaps.cs').read_text()+'\n')
replace('        growths=new Transform','        // Use the booth chair')
replace('        var prop=Prefab','        int j=0;')
replace('            bool hands=r.transform','        // Restore source resolution','        }\n')
replace('                for(int n=0;n<growths.Length;n++){','                cam.Render();')
replace('    void AttachGrowths','    GameObject chair,partnerChair;')
src=src.replace('AttachGrowths();','ReplaceLasha();').replace('Shot(PerformanceTime(i/30f),i/30f);','Shot(i/30f);')
src=src.replace('var handle=Node("Stamp");','var handle=Node("Stamp"); if(j==0)green=handle.transform;').replace('Second Suspect •','Two Taps •')
replace("                    if(pair.Key.transform.IsChildOf(arms.root))","                }\n                cam.Render();")
Path(sys.argv[1]).write_text(src)
