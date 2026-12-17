// Standalone design previews. Run in this directory with the Windows .NET Framework C# compiler.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Drawing.Imaging;
class SessionKeys
{
    static Graphics g;
    static readonly string[] status = { "#FFBA38", "#40E49C", "#FF7185" };
    static readonly string[] body = { "#6E3A02", "#005139", "#7C1C36" };
    static readonly string[] names = { "CODEX", "CODEX", "Huygens", "Pauli", "Dewey" };
    static readonly int[] state = { 0, 1, 0, 1, 2 };
    static readonly int[] minutes = { 8, 15, 1, 6, 9 }, percent = { 54, 34, 26, 25, 20 };
    const string Ink = "#080E18", Paper = "#FFFFFF", Blue = "#62CAFF", Purple = "#CAA7FF";
    static Color C(string c) { return ColorTranslator.FromHtml(c); }
    static void Rect(string c, float x, float y, float w, float h) {
        using (var b = new SolidBrush(C(c))) g.FillRectangle(b,x,y,w,h);
    }
    static GraphicsPath Round(float x,float y,float w,float h,float r) {
        var p = new GraphicsPath();
        p.AddArc(x,y,r*2,r*2,180,90); p.AddArc(x+w-r*2,y,r*2,r*2,270,90);
        p.AddArc(x+w-r*2,y+h-r*2,r*2,r*2,0,90); p.AddArc(x,y+h-r*2,r*2,r*2,90,90);
        p.CloseFigure(); return p;
    }
    static void Box(string c,float x,float y,float w,float h,float r) {
        using (var p = Round(x,y,w,h,r)) using (var b = new SolidBrush(C(c))) g.FillPath(b,p);
    }
    static void Label(string text,string color,float size,float x,float cy,float width,bool left=false,bool normal=false) {
        using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
        using (var b = new SolidBrush(C(color))) {
            fmt.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
            fmt.Alignment = left ? StringAlignment.Near : StringAlignment.Center;
            fmt.LineAlignment = StringAlignment.Center;
            for (;size>8;size-=0.5f) using (var f = new Font("Segoe UI",size,normal ? FontStyle.Regular : FontStyle.Bold,GraphicsUnit.Pixel)) {
                if (g.MeasureString(text,f,500,fmt).Width>width) continue;
                g.DrawString(text,f,b,new RectangleF(x,cy-21,width,40),fmt);
                return;
            }
        }
    }
    static void Symbol(int s,string color,float x,float y,float scale=1) {
        var save = g.Save(); g.TranslateTransform(x,y); g.ScaleTransform(scale,scale);
        if (s==0) {
            using (var b = new SolidBrush(C(color))) g.FillPolygon(b,new Point[]{new Point(-5,-7),new Point(7,0),new Point(-5,7)});
        } else if (s==1) {
            using (var p = new Pen(C(color),3.1f)) {
                p.LineJoin = LineJoin.Round; p.StartCap=p.EndCap=LineCap.Round;
                g.DrawLines(p,new Point[]{new Point(-6,0),new Point(-2,4),new Point(6,-5)});
            }
        } else { Box(color,-6,-6.5f,4.5f,13,1); Box(color,1.5f,-6.5f,4.5f,13,1); }
        g.Restore(save);
    }
    static void Identity(int i,string color,float y,float size) {
        if(i<2) { Label(names[i],color,size-1,2,y,92); return; }
        using (var p = new Pen(C(color),2.05f)) {
            p.LineJoin = LineJoin.Round;
            g.DrawLines(p,new PointF[]{new PointF(6,y-6),new PointF(6,y+1),new PointF(16,y+1)});
            g.DrawLines(p,new PointF[]{new PointF(12,y-3),new PointF(16,y+1),new PointF(12,y+5)});
        }
        Label(names[i],color,size,19,y,74);
    }
    static void Project(int i,float cy,float size,float gap,int pad=4) {
        Label(i==0?"Stream":"Workflow",Paper,size,pad,cy-gap/2,96-2*pad);
        Label(i==0?"Deck XL":"Visualizer",Paper,size,pad,cy+gap/2,96-2*pad);
    }
    static void Stats(int i,string color,string mark) {
        Symbol(state[i],mark,12,84,0.9f);
        Label(minutes[i]+"m",color,15,22,84,29);
        Label(percent[i]+"%",color,15,54,84,39);
    }
    static void Key(int row,int i) {
        string id = i<2 ? Blue : Purple;
        int s = state[i]; string accent = status[s];
        var save = g.Save();
        using (var p=Round(0,0,96,96,9)) g.SetClip(p);
        Rect("#101925",0,0,96,96);
        if (row==0) {
            Rect(body[s],0,0,96,96);
            Rect("#121C2B",0,0,96,24);
            Identity(i,id,12,17);
            Project(i,47,19,21);
            Stats(i,Paper,accent);
        } else if (row==1) {
            Rect(id,0,0,96,24);
            Identity(i,Ink,12,17);
            Project(i,47.5f,19,21);
            Rect(accent,0,72,96,24);
            Stats(i,Ink,Ink);
        } else {
            Box(accent,0,0,96,96,9);
            Box("#0A111D",3,3,90,90,6);
            Symbol(s,accent,48,15,1.05f);
            Label(names[i],id,22,7,35,82);
            Project(i,68,17,19,8);
        }
        g.Restore(save);
    }
    static void Main() {
        foreach (int scale in new[]{1,2}) using (var bmp = new Bitmap(576*scale,492*scale))
        using (g=Graphics.FromImage(bmp)) {
            g.ScaleTransform(scale,scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(C("#090D14"));
            string[] states = {"Working","Ready","Waiting"};
            for(int j=0;j<3;j++) {
                int x = new[]{24,218,403}[j];
                Symbol(j,status[j],x+8,25);
                Label(states[j],status[j],16,x+24,25,100,true);
            }
            Rect("#2A333E",24,48,528,1);
            string[] labels = {"Full color","Status band","Outline"};
            string[] details = {"Status fills the key","Status sits below the project","Larger names, no time or percentage"};
            for(int row=0;row<3;row++) {
                int y=74+row*144;
                Box("#293544",24,y-11,22,22,5);
                Label(((char)('A'+row)).ToString(),Paper,14,24,y,22);
                Label(labels[row],Paper,17,55,y,170,true);
                Label(details[row],"#ADBDCF",14,218,y,330,true,true);
                for(int i=0;i<5;i++) {
                    var save = g.Save();
                    g.TranslateTransform(24+108*i,y+17);
                    Key(row,i);
                    g.Restore(save);
                }
            }
            bmp.Save(scale==1?"session-options.png":"session-options-2x.png",ImageFormat.Png);
        }
    }
}
