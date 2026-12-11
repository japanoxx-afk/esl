using System;
using System.Drawing;
using System.Windows.Forms;

namespace Esl {
    // 어두운 배경에서 비활성 버튼 글자가 검게 묻히지 않도록 직접 그립니다.
    sealed class DarkButton : Button {
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            if(Enabled)return;
            var r=ClientRectangle; r.Inflate(-3,-3);
            using(var b=new SolidBrush(BackColor))e.Graphics.FillRectangle(b,r);
            TextRenderer.DrawText(e.Graphics,Text,Font,r,Color.FromArgb(125,110,80),TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        }
    }

    // 런처 창: 옵션을 고르고 '게임 시작'을 누르면 게임이 실행됩니다. 옵션은 바꾸는 즉시 저장됩니다.
    public sealed class LauncherForm : Form {
        static readonly Color Back=Color.FromArgb(28,24,18),Gold=Color.FromArgb(214,180,110),Text1=Color.FromArgb(230,220,195),Dim=Color.FromArgb(190,180,150);
        static readonly int[] Speeds={100,200,400,800};
        readonly RadioButton normal=new RadioButton(),wide=new RadioButton();
        readonly CheckBox intro=new CheckBox(),record=new CheckBox(),autoUpdate=new CheckBox();
        readonly ComboBox speed=new ComboBox();
        readonly TextBox folder=new TextBox();
        readonly Label status=new Label();
        readonly Button start=new DarkButton(),replays=new DarkButton(),change=new DarkButton(),update=new DarkButton();
        bool gameRunning,busy;

        public event Action StartRequested,ReplaysRequested,FolderRequested,UpdateRequested;

        public LauncherForm(Settings settings) {
            Text="ESL 런처 "+AppInfo.Version; ClientSize=new Size(480,452);
            FormBorderStyle=FormBorderStyle.FixedSingle; MaximizeBox=false; StartPosition=FormStartPosition.CenterScreen;
            BackColor=Back; ForeColor=Text1; Font=new Font("맑은 고딕",9f);

            Controls.Add(new Label{Text="임진록2+ 조선의 반격 ESL",Bounds=new Rectangle(18,14,440,32),ForeColor=Gold,Font=new Font("맑은 고딕",15f,FontStyle.Bold)});

            Title("화면 크기 (해상도)",60);
            Option(normal,"기본  800×600 (4:3)",86,settings.WideScreen==false);
            Option(wide,"와이드  1024×600 (16:9에 가까움)",112,settings.WideScreen);

            Title("게임",148);
            Option(intro,"인트로 영상 건너뛰기",174,settings.SkipIntro);
            Option(record,"전투 자동 녹화",200,settings.RecordReplays);
            Controls.Add(new Label{Text="리플레이 시작 배속",Bounds=new Rectangle(30,231,130,20)});
            speed.DropDownStyle=ComboBoxStyle.DropDownList; speed.Bounds=new Rectangle(164,228,80,24);
            foreach(int v in Speeds)speed.Items.Add((v/100)+"배");
            speed.SelectedIndex=Math.Max(0,Array.IndexOf(Speeds,settings.ReplaySpeed)); Controls.Add(speed);

            Title("게임 폴더",268);
            folder.Bounds=new Rectangle(30,295,344,23); folder.ReadOnly=true; folder.BackColor=Color.FromArgb(40,34,26); folder.ForeColor=Text1; folder.BorderStyle=BorderStyle.FixedSingle; folder.TabStop=false; Controls.Add(folder);
            Style(change,"변경",new Rectangle(382,293,80,27));

            Option(autoUpdate,"런처를 켤 때 업데이트 확인",332,settings.AutoUpdate); autoUpdate.Width=230;
            Style(update,"지금 업데이트 확인",new Rectangle(322,330,140,27));

            status.Bounds=new Rectangle(18,368,444,20); status.ForeColor=Dim; status.AutoEllipsis=true; Controls.Add(status);
            Style(replays,"리플레이 목록",new Rectangle(18,396,130,40));
            Style(start,"게임 시작",new Rectangle(282,396,180,40)); start.Font=new Font("맑은 고딕",12f,FontStyle.Bold);
            AcceptButton=start;

            EventHandler save=delegate {
                settings.WideScreen=wide.Checked; settings.SkipIntro=intro.Checked; settings.RecordReplays=record.Checked;
                settings.AutoUpdate=autoUpdate.Checked; settings.ReplaySpeed=Speeds[speed.SelectedIndex]; settings.Save();
                if(gameRunning)SetStatus("바꾼 설정은 게임을 껐다가 다시 켜면 적용됩니다.");
            };
            wide.CheckedChanged+=save; intro.CheckedChanged+=save; record.CheckedChanged+=save; autoUpdate.CheckedChanged+=save; speed.SelectedIndexChanged+=save;
            start.Click+=delegate { if(StartRequested!=null)StartRequested(); };
            replays.Click+=delegate { if(ReplaysRequested!=null)ReplaysRequested(); };
            change.Click+=delegate { if(FolderRequested!=null)FolderRequested(); };
            update.Click+=delegate { if(UpdateRequested!=null)UpdateRequested(); };
            Shown+=delegate { start.Focus(); };
        }

        public void SetStatus(string s) { status.Text=s; }
        public void SetFolder(string path) { folder.Text=path??"게임 폴더를 찾지 못했습니다. '변경'을 눌러 선택하세요."; }
        public void SetState(bool gameRunning,bool busy) { this.gameRunning=gameRunning; this.busy=busy; ApplyState(); }
        void ApplyState() {
            start.Enabled=!gameRunning&&!busy; start.Text=gameRunning?"게임 실행 중":"게임 시작";
            update.Enabled=change.Enabled=!gameRunning&&!busy;
        }

        void Title(string text,int y) {
            Controls.Add(new Label{Text=text,Bounds=new Rectangle(18,y,300,22),ForeColor=Gold,Font=new Font("맑은 고딕",10f,FontStyle.Bold)});
        }
        void Option(ButtonBase b,string text,int y,bool on) {
            b.Text=text; b.Bounds=new Rectangle(30,y,420,24); Controls.Add(b);
            var r=b as RadioButton; if(r!=null)r.Checked=on; else ((CheckBox)b).Checked=on;
        }
        void Style(Button b,string text,Rectangle r) {
            b.Text=text; b.Bounds=r; b.FlatStyle=FlatStyle.Flat; b.BackColor=Color.FromArgb(36,30,22); b.ForeColor=Gold;
            b.FlatAppearance.BorderColor=Color.FromArgb(150,112,56); b.FlatAppearance.MouseOverBackColor=Color.FromArgb(60,48,32); Controls.Add(b);
        }
    }
}
