    Transform green;
    static void Direct(Actor a,bool right,V dir,V across){
        var h=a.Bone(right?B.RightHand:B.LeftHand);
        var m=a.Bone(right?B.RightMiddleProximal:B.LeftMiddleProximal);
        var index=a.Bone(right?B.RightIndexProximal:B.LeftIndexProximal);
        var little=a.Bone(right?B.RightLittleProximal:B.LeftLittleProximal);
        if(!m||!index||!little)return;
        var basis=Quaternion.LookRotation(m.position-h.position,index.position-little.position);
        h.rotation=Quaternion.LookRotation(dir,across)*Quaternion.Inverse(basis)*h.rotation;
    }
    void Shot(float t){
        float E(float a,float b)=>Ease(a,b,t);
        float P(float a,float b,float c,float d)=>Beat(t,a,b,c,d);
        float Tap(float hit)=>P(hit-.26f,hit-.09f,hit-.08f,hit)+.18f*P(hit,hit+.055f,hit+.07f,hit+.15f);
        float shake=Sin(4*t),sway=Sin(2*t);
        float desk=Tap(10.6f)+Tap(13.06f)+Tap(13.51f)+Tap(22.67f);
        float glass=Tap(30.80f)+Tap(31.36f);
        bool first=t<2.85f;
        bool masked=t>=18.75f;
        bool human=t>=4&&t<12.22f;
        bool monster=first||t>=12.22f&&t<15;
        l.root.gameObject.SetActive(monster);
        s.root.gameObject.SetActive(human||first);
        w.root.gameObject.SetActive(masked||first);
        cam.nearClipPlane=.03f;
        key.transform.position=new V(1.31f,2.9f,-10.24f);
        key.intensity=.57f;gateLight.enabled=false;
        float look=P(6.25f,7.25f,8.28f,9.22f)+P(15,15.72f,17.9f,18.75f)+E(31.42f,32.28f);
        float lean=P(2.85f,3.49f,3.8f,4.5f)+P(23,24.3f,25.07f,26.3f);
        chair.transform.position=chairBase+V.left*.78f;
        partnerChair.transform.position=chairBase+V.right*.78f;
        g.Pose(new V(1.04f,.91f,-12.14f),0,t*.58f,0,0,true);
        partner.Pose(new V(2.60f,.91f,-12.14f),-8,t*.54f+.41f,0,0,true);
        g.Turn(B.Spine,5+7*lean+sway,14*look,shake*2);
        g.Turn(B.Chest,3,12*look,0);
        g.Turn(B.Head,-11+3*shake,40*look+5*sway,-8*lean+3*shake);
        var handle=green.GetComponent<Renderer>().bounds.center;
        float reach=P(23.17f,24.64f,25.15f,26.14f);
        g.Reach(true,V.Lerp(new V(1.31f,1.59f,-11.46f),handle+new V(.01f,.24f,-.09f),reach)+V.up*.15f*Sin(PI*reach),1);
        Direct(g,true,new V(.16f,-.29f,1),V.left);
        g.Reach(false,new V(.8f,1.49f+.15f*lean,-11.43f),1);
        Direct(g,false,V.forward,V.right);
        float turn=P(6.5f,7.46f,8.22f,9.5f)+P(15.44f,16.34f,17.55f,18.75f)+E(31.8f,33.01f);
        partner.Turn(B.Spine,8+2*sway-4*desk,-15*turn,1);
        partner.Turn(B.Chest,3,-9*turn,1);
        partner.Turn(B.Head,-10+2*shake+7*desk,-43*turn+2*sway,3*shake+13*E(32.86f,33.68f));
        partner.Reach(true,new V(2.96f,1.5f,-11.45f),1);
        Direct(partner,true,V.forward,V.left);
        partner.Reach(false,new V(2.39f,1.475f+.115f*desk,-11.45f),1);
        Direct(partner,false,new V(.04f,-.22f+.48f*desk,1),V.right);
        if(first){
            s.Pose(new V(11.86f,-.11f,-8.82f),-90,t);
            w.Pose(new V(10.16f,-.11f,-8.82f),-90,t);
            l.Pose(new V(8.46f,-.11f,-8.82f),-90,t*.34f);
            l.Turn(B.Head,-14,5*sway,6);
            var eye=new V(10.49f-3.38f*t+.94f*t*E(1,1.7f),2.18f+.22f*E(1,2.6f),-8.82f+.12f*sway);
            eye.x=Lerp(eye.x,7.30f+.19f*E(1.7f,2.85f),E(.78f,1.5f));
            foreach(var a in new[]{l,w,s})a.root.gameObject.SetActive(eye.x<a.Bone(B.Chest).position.x-.38f);
            var focus=V.Lerp(eye+V.right*2,l.Head-V.up*.095f,E(.8f,1.64f));
            Frame(focus,eye-focus,72-31*E(1,2.82f));
            Crawl(t+3.96f);
        }
        if(human||masked||monster&&!first){
            Actor a=human?s:masked?w:l;
            float e=t-(human?4:masked?18.75f:12.22f);
            float walk=1-Ease(.4f,.95f,e);
            var pos=mark+V.right*(human||masked?1.95f*(1-Ease(-.18f,.71f,e)):0);
            a.Pose(pos,180+(human||masked?90*(1-Ease(.41f,.94f,e)):0),t*.62f,human||masked?walk:0,e*1.6f);
            float no=P(25,25.34f,26.34f,26.75f);
            a.Turn(B.Head,(monster?-15:5)+3*sway,shake*4+no*Sin((t-25)*12)*26-13*E(26.38f,27.49f),sway*5);
            a.Turn(B.Spine,2*sway+8*E(29,30.29f),3*shake,0);
            if(monster)Crawl(t-7.93f);
            if(human)s.Reach(true,s.Head+new V(-.30f+.07f*shake,-.32f,-.26f),P(10.9f,11.46f,12,12.3f));
            if(masked){
                float point=E(26.59f,27.71f)*(1-E(29.03f,29.69f));
                float knock=E(29.03f,30.17f)*(1-E(31.53f,32.13f));
                var target=V.Lerp(w.Head+new V(.19f,-.31f,-.66f),new V(2.02f,2.12f,-10.01f+.23f*glass),knock);
                w.Reach(false,target,point+knock);
                if(t>26.59f){
                    var dir=V.Lerp(new V(.51f,.06f,-.86f),new V(.03f,.56f,-.83f),knock).normalized;
                    Direct(w,false,dir,V.up);
                    w.Bone(B.LeftThumbProximal).Rotate(0,0,-28);
                    foreach(var bone in new[]{B.LeftMiddleProximal,B.LeftRingProximal,B.LeftLittleProximal,B.LeftIndexProximal}){
                        if(!w.Bone(bone))continue;
                        bool index=bone==B.LeftIndexProximal;
                        V bend=index?dir:V.left;
                        var joint=w.Bone(bone);
                        var mid=w.Bone(bone+1);
                        var tip=w.Bone(bone+2);
                        joint.rotation=Quaternion.FromToRotation(mid.position-joint.position,index?dir:bend+dir*.38f)*joint.rotation;
                        mid.rotation=Quaternion.FromToRotation(tip.position-mid.position,index?dir:-dir+.23f*bend)*mid.rotation;
                    }
                }
            }
        }
        void Close(Actor a,float fov,float x=0){
            var aim=a.Head-V.up*.13f;
            Frame(aim,new V(x,.035f,a==partner||a==g?1.23f:-2.66f),fov);
        }
        void Desk(float e){
            var aim=new V(2.38f,1.55f,-11.28f);
            Frame(aim,new V(-.55f+.105f*e,.38f,-.46f+.07f*e),54-e*4);
        }
        void Window(float e,Actor a){
            float f=Ease(0,1.71f,e);
            var eye=V.Lerp(new V(1.82f,2.56f,-15.13f),new V(1.82f+.08f*shake,2.41f,-12.21f),f);
            var aim=V.Lerp(mark+V.up*2.08f,a.Head-V.up*.22f,f);
            Frame(aim,eye-aim,72-42*f-1.7f*e);
        }
        if(first)return;
        if(t<4)Close(g,49-14*E(2.85f,4),.22f-.29f*E(2.85f,4));
        else if(t<6.78f)Window(t-4,s);
        else if(t<9.26f){
            var aim=V.Lerp(g.Head,partner.Head,E(6.78f,8.25f))-V.up*.19f;
            Frame(aim,new V(.42f-.64f*E(6.78f,9.26f),.12f,1.56f),54-14*E(7,9.26f));
        }else if(t<10.99f)Desk(t-9.26f);
        else if(t<12.22f)Close(s,29-6*E(10.99f,12.22f),.1f*sway);
        else if(t<13.85f)Desk(t-12.22f);
        else if(t<15)Close(l,24-7*E(13.85f,15),.13f*shake);
        else if(t<18.75f){
            var aim=V.Lerp(g.Head,partner.Head,.5f+.49f*E(16.5f,18.75f))-V.up*.14f;
            Frame(aim,new V(.47f-.63f*E(15,18.75f),.29f,2.13f-.78f*E(16,18.75f)),83-49*E(16.15f,18.75f));
        }else if(t<21.8f)Window(t-18.75f,w);
        else if(t<23.21f)Desk(t-21.8f);
        else if(t<25.03f){
            var aim=V.Lerp(g.Hand(true),handle,.6f);
            Frame(aim,new V(.24f-.15f*reach,.6f,-.5f),65-17*reach);
        }else if(t>=28.04f&&t<29.17f){Close(partner,43-9*E(28,29.17f),-.35f);
        }else if(t<31.76f){
            float show=E(26.56f,27.56f),knock=E(29,30.23f);
            var aim=V.Lerp(w.Head-V.up*.096f,w.Hand(false),.54f*show+.13f*knock);
            var eye=new V(1.78f-.19f*show+.29f*knock+.08f*sway,2.36f-.06f*knock,-12.06f+.45f*knock);
            Frame(aim,eye-aim,19+17*show-11*knock-.85f*glass,3*show);
        }else{
            var aim=partner.Head+V.left*.117f-V.up*(.14f-.095f*E(31.77f,33.95f));
            Frame(aim,new V(-1.02f+.19f*E(31.77f,34),.05f,.69f),48-16*E(31.76f,34),-4*E(32,34));
        }
    }
