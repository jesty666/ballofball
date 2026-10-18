using Ball.Domain;

namespace Ball.Runtime
{
    public sealed partial class WorldRenderer
    {
        // Bodies and viruses share one ordered depth space. Equal mass leaves
        // the virus above the body; only a strictly larger body covers it.
        private void AssignWorldDepths(IMatchReadModel model,int bodyCount)
        {
            int capacity=model.Viruses.Length;
            if(virusOrder==null||virusOrder.Length!=capacity){virusOrder=new int[capacity];virusDepths=new float[capacity];}
            int count=0;
            for(int id=0;id<capacity;id++)if(model.VirusActive[id])
            {
                int at=count++;
                while(at>0&&model.VirusMass[virusOrder[at-1]]>model.VirusMass[id]){virusOrder[at]=virusOrder[at-1];at--;}
                virusOrder[at]=id;
            }
            int body=0,virus=0,rank=0;
            while(body<bodyCount||virus<count)
            {
                float depth=-.01f-rank++*BodyDepthStep;
                if(body<bodyCount&&(virus>=count||presentedBodies[order[body]].Mass<=model.VirusMass[virusOrder[virus]]))
                    bodyDepths[order[body++]]=depth;
                else virusDepths[virusOrder[virus++]]=depth;
            }
        }
    }
}
