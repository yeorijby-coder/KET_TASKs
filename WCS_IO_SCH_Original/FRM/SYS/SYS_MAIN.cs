//프로그램작성자	: 주영기
//작성일		: 20190722
//화면개요	    : 입/출고 스케쥴러 작업처리
//변경이력	    : 이승범 2019.09/19 S/C의 작업처리상태 LEVEL정보를 해당 상태에 맞게 변경.
//              : 2019.11.01 입고분과 변경추가.
//              : 2019.11.02 화면감시기능 변경추가. / FireRet = 8 (추가완료) 상태값..
//              : 2019.11.12 입고분과 빈 셀에러 발생 시 CELL_STA에 MARKING 후 화면감시에서 상태를 자동으로 처리하도록 보완.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

using System.Threading;
using System.Net.Sockets;
using System.Data.OleDb;
using Samoh_Lib;
using log4net;
using log4net.Config;
using System.Collections;
using System.Diagnostics;
using System.Runtime.CompilerServices;


namespace TSK_COMM_IOSCH
{
    //  로그 한 줄이 어느 파일 / 어느 함수에서 나왔는지 같이 나른다.
    //  strFile / strFunc 는 부르는 쪽에서 [CallerFilePath] / [CallerMemberName] 로 채워진다.
    public delegate void PsMsgView(string pMsg, string pObjID, string pCommTyp, string pTgm, int nId, cDefApp.eLogMsgType pMsgTyp, string strFile, string strFunc);
	public delegate void DelPsMsgLog(DateTime LogDate, string strMsg, int nId);

	public partial class SYS_MAIN : Form
	{
        /*
         * 로그 리스트뷰 열 순서. Designer 의 CH01~ 순서와 반드시 같이 간다.
         *   TIMESTAMP | THREAD NO | Command | FILE | FUNCTION | LUGG NO | Message
         *   처음에는 TIMESTAMP / LUGG NO / Message 만 보이고 나머지는 접혀 있다. (헤더 오른쪽 클릭으로 켠다)
         *   LUGG NO 는 메시지 안의 "[작업번호:1234]" 에서 뽑아 따로 보여 준다. (LuggNoOf)
         * FILE / FUNCTION 은 그 로그를 남긴 소스 파일과 함수다.
         * 헤더를 오른쪽 클릭하면 열을 켜고 끌 수 있다. (ListViewColumnMenu)
         */
        private const int COL_TIME    = 0;
        private const int COL_THREAD  = 1;
        private const int COL_COMMAND = 2;
        private const int COL_FILE    = 3;
        private const int COL_FUNC    = 4;
        private const int COL_LUGG    = 5;
        private const int COL_MSG     = 6;

        // @.로그 열 보이기/숨기기 (탭 3개 각각)
        private ListViewColumnMenu m_ColMenu1F;
        private ListViewColumnMenu m_ColMenu3F;
        private ListViewColumnMenu m_ColMenuBOX;
        private ListViewColumnMenu m_ColMenuLOG;
        private ListViewColumnMenu m_ColMenuFLOW;
        private ListViewColumnMenu m_ColMenuMAG;
        private ListViewColumnMenu m_ColMenuSEAM;

		private string m_StrConnecString; //DataBase Connection 문자열.
        // (기존 설비 스레드 cThread_CV/cThread_SC/cThread_R 은 현장 구성에서 제외됨 - 참고용으로만 보존)
        /*
         * 통합판 : 층별 스케줄러 스레드 3개
         *
         *   1F / 3F / BOX 는 호출하는 스케줄 함수 목록도, 코어 로직도 서로 달라
         *   클래스를 층별로 나눠 두었다. (cThread_SCH_1F / _3F / _BOX)
         *   화면에서는 슬롯 0 / 1 / 2 로 다룬다.
         */
        private cThread_SCH_1F  m_Sch1F  = null;
        private cThread_SCH_3F  m_Sch3F  = null;
        private cThread_SCH_BOX m_SchBOX = null;
        private cThread_MAG     m_SchMAG = null;     // @.팔레트 매거진(207) 모니터 스레드 (매거진(3F) 탭, 읽기 전용)
        private cThread_SEAM    m_SchSEAM = null;    // @.구↔신 라인 이음새 모니터 스레드 (이음새 탭, 읽기 전용, 1F·3F 공통)
        private cThread_FLOW    m_SchFLOW = null;    // @.1층 출고 유량 모니터 스레드 (유량(1F) 탭, 읽기 전용)
        private cThread_LOG     m_SchLOG = null;     // @.오래된 로그 삭제 스레드 (LOG삭제 탭)

        private const int SCH_CNT = 7;
        private static readonly string[] SCH_NAME = new string[] { "1층(1F)", "3층(3F)", "BOX", "공통(LOG삭제/접수/랙투랙)", "유량(1F)", "매거진(3F)", "이음새" };
        private static readonly int[] SCH_THGBN = new int[] {
            (int)cDefApp.eThGbn.SCH_GR01,
            (int)cDefApp.eThGbn.SCH_GR02,
            (int)cDefApp.eThGbn.SCH_GR03,
            (int)cDefApp.eThGbn.SCH_GR04,
            (int)cDefApp.eThGbn.SCH_GR05,
            (int)cDefApp.eThGbn.SCH_GR06,
            (int)cDefApp.eThGbn.SCH_GR07 };

        // @.ENV_IOSCH.INI [SCH] 에서 읽는 슬롯별 사용여부 키 이름
        private static readonly string[] SCH_USEKEY = new string[] { "USE_1F", "USE_3F", "USE_BOX", "USE_LOG", "USE_FLOW", "USE_MAG", "USE_SEAM" };

        // @.실제로 기동할 슬롯인지. (WrkThStart 에서 INI 를 읽어 채운다)
        private bool[] m_bSchUse = new bool[SCH_CNT] { true, true, true, true, true, true, true };

        // @.슬롯의 스레드 객체를 얻는다. (없으면 null = 중지 상태)
        private Thread GetSchThread(int slot)
        {
            switch (slot)
            {
                case 0: return (m_Sch1F  == null) ? null : m_Sch1F.m_Thread;
                case 1: return (m_Sch3F  == null) ? null : m_Sch3F.m_Thread;
                case 2: return (m_SchBOX == null) ? null : m_SchBOX.m_Thread;
                case 3: return (m_SchLOG == null) ? null : m_SchLOG.m_Thread;
                case 4: return (m_SchFLOW == null) ? null : m_SchFLOW.m_Thread;
                case 5: return (m_SchMAG == null) ? null : m_SchMAG.m_Thread;
                case 6: return (m_SchSEAM == null) ? null : m_SchSEAM.m_Thread;
            }
            return null;
        }

        // @.슬롯의 수동 중지 지시 플래그
        private bool GetSchStop(int slot)
        {
            switch (slot)
            {
                case 0: return (m_Sch1F  != null) && m_Sch1F.m_bManualStop;
                case 1: return (m_Sch3F  != null) && m_Sch3F.m_bManualStop;
                case 2: return (m_SchBOX != null) && m_SchBOX.m_bManualStop;
                case 3: return (m_SchLOG != null) && m_SchLOG.m_bManualStop;
                case 4: return (m_SchFLOW != null) && m_SchFLOW.m_bManualStop;
                case 5: return (m_SchMAG != null) && m_SchMAG.m_bManualStop;
                case 6: return (m_SchSEAM != null) && m_SchSEAM.m_bManualStop;
            }
            return false;
        }
        private void SetSchStop(int slot, bool v)
        {
            switch (slot)
            {
                case 0: if (m_Sch1F  != null) m_Sch1F.m_bManualStop  = v; break;
                case 1: if (m_Sch3F  != null) m_Sch3F.m_bManualStop  = v; break;
                case 2: if (m_SchBOX != null) m_SchBOX.m_bManualStop = v; break;
                case 3: if (m_SchLOG != null) m_SchLOG.m_bManualStop = v; break;
                case 4: if (m_SchFLOW != null) m_SchFLOW.m_bManualStop = v; break;
                case 5: if (m_SchMAG != null) m_SchMAG.m_bManualStop = v; break;
                case 6: if (m_SchSEAM != null) m_SchSEAM.m_bManualStop = v; break;
            }
        }

        // @.슬롯의 스레드를 새로 만들어 기동한다.
        private void StartSchThread(int slot)
        {
            int thGbn = SCH_THGBN[slot];
            switch (slot)
            {
                case 0:
                    m_Sch1F.m_Thread = new Thread(new ParameterizedThreadStart(m_Sch1F.Thread_Doing));
                    m_Sch1F.m_Thread.IsBackground = true;
                    m_Sch1F.m_Thread.Start(thGbn);
                    break;
                case 1:
                    m_Sch3F.m_Thread = new Thread(new ParameterizedThreadStart(m_Sch3F.Thread_Doing));
                    m_Sch3F.m_Thread.IsBackground = true;
                    m_Sch3F.m_Thread.Start(thGbn);
                    break;
                case 2:
                    m_SchBOX.m_Thread = new Thread(new ParameterizedThreadStart(m_SchBOX.Thread_Doing));
                    m_SchBOX.m_Thread.IsBackground = true;
                    m_SchBOX.m_Thread.Start(thGbn);
                    break;
                case 3:
                    m_SchLOG.m_Thread = new Thread(new ParameterizedThreadStart(m_SchLOG.Thread_Doing));
                    m_SchLOG.m_Thread.IsBackground = true;
                    m_SchLOG.m_Thread.Start(thGbn);
                    break;
                case 4:
                    m_SchFLOW.m_Thread = new Thread(new ParameterizedThreadStart(m_SchFLOW.Thread_Doing));
                    m_SchFLOW.m_Thread.IsBackground = true;
                    m_SchFLOW.m_Thread.Start(thGbn);
                    break;
                case 5:
                    m_SchMAG.m_Thread = new Thread(new ParameterizedThreadStart(m_SchMAG.Thread_Doing));
                    m_SchMAG.m_Thread.IsBackground = true;
                    m_SchMAG.m_Thread.Start(thGbn);
                    break;
                case 6:
                    m_SchSEAM.m_Thread = new Thread(new ParameterizedThreadStart(m_SchSEAM.Thread_Doing));
                    m_SchSEAM.m_Thread.IsBackground = true;
                    m_SchSEAM.m_Thread.Start(thGbn);
                    break;
            }
        }

        /*
         * 스레드 상태 표시 클릭 - 스레드 중지/시작 수동 제어
         *
         *   동작 중이면  "스레드를 중지하시겠습니까?"
         *   중지 상태면  "스레드를 시작 하시겠습니까?"
         *   를 물어보고, 예 를 고르면 해당 스레드를 중지하거나 시작한다.
         */
        private void PsHookSchClick(int slot)
        {
            Panel pnl = pnlTop;
            Control ctrl = m_Maindefine.PfCtlFind(ref pnl, "picDbCn" + slot.ToString());
            if (ctrl == null) return;

            // @.중복 배선 방지 후 걸기
            ctrl.Click -= picSch_Click;
            ctrl.Click += picSch_Click;
        }

        private void picSch_Click(object sender, EventArgs e)
        {
            PictureBox pic = sender as PictureBox;
            if (pic == null) return;

            int slot;
            if (!int.TryParse(pic.Name.Substring("picDbCn".Length), out slot)) return;
            if (slot < 0 || slot >= SCH_CNT) return;

            Thread th = GetSchThread(slot);
            bool bRunning = (th != null) && th.IsAlive && !GetSchStop(slot);

            if (bRunning)
            {
                if (MessageBox.Show(this,
                        SCH_NAME[slot] + " 스레드를 중지하시겠습니까?",
                        "스레드 중지",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;

                SetSchStop(slot, true);

                // @.스레드가 내려가기 전이라도 중지 지시를 화면에 먼저 보여준다.
                SetDisplay(pnlTop, slot, "picDbCn" + slot.ToString(), "D");
                PsMsgViewMain("[수동 중지] " + SCH_NAME[slot] + " 스레드 중지를 지시했습니다.", slot);
            }
            else
            {
                if (MessageBox.Show(this,
                        SCH_NAME[slot] + " 스레드를 시작 하시겠습니까?",
                        "스레드 시작",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;

                SetSchStop(slot, false);

                // @.내려간 상태면 바로 띄우고, 아직 정리 중이면 Thread_Tick(5초)이 이어받는다.
                if (GetSchThread(slot) == null) StartSchThread(slot);

                SetDisplay(pnlTop, slot, "picDbCn" + slot.ToString(), "T");
                PsMsgViewMain("[수동 시작] " + SCH_NAME[slot] + " 스레드 시작을 지시했습니다.", slot);
            }
        }

        private cLogThread[] m_thLogging = new cLogThread[200]; //Thread 객체.

		private MainClass m_Maindefine = new MainClass();
		private string m_strRtnMsg = ""; //리턴 문자열.
        private Object thisLock = new object();


        // @@.타이틀 표시 정보
        private const string TITLE_BASE = "WCS_IO_SCH";   // @.기본 타이틀
        private cTitleBar m_TitleBar;                       // @.타이틀 표시/스크롤 제어

        /*
         * PsSetMainTitle
         *   WCS_IO_SCH_* [DB(DB종류) : DB명@계정/IP:PORT]
         *   표시내용이 현재 창 폭보다 길면 왼쪽으로 흘러간다.
         */
        #region[Method]@@@.타이틀에 시스템 구성정보 표시
        private void PsSetMainTitle()
        {
            string strTitle = TITLE_BASE + " " + cTitleBar.GfDbInfo();

            if (m_TitleBar == null) m_TitleBar = new cTitleBar(this);

            m_TitleBar.SetTitle(PutBuildStamp(strTitle));   // 빌드 시각 포함 (2026-11-09)
        }
        #endregion

		#region@@@.생성자
		public SYS_MAIN()
		{
			InitializeComponent();

            // @.LUGG NO 열을 FUNCTION 다음(Message 앞)에 넣는다. 메뉴가 열 폭을 기억하기 전에 해야 한다.
            foreach (ListView lv in new ListView[] { this.lsvR, this.lsvR3F, this.lsvRBOX, this.lsvRLOG, this.lsvRFLOW, this.lsvRMAG, this.lsvRSEAM })
            {
                ColumnHeader chLugg = new ColumnHeader();
                chLugg.Text = "LUGG NO";
                chLugg.Width = 80;
                lv.Columns.Insert(COL_LUGG, chLugg);

                // @.헤더를 왼쪽 클릭하면 그 열로 정렬한다. (오름차순 -> 내림차순 -> 원래 순서(들어온 순))
                lv.HeaderStyle = ColumnHeaderStyle.Clickable;
                lv.ColumnClick += new ColumnClickEventHandler(LogList_ColumnClick);
            }

            // @.헤더 오른쪽 클릭으로 열을 켜고 끌 수 있게 한다.
            m_ColMenu1F  = new ListViewColumnMenu(this.lsvR);
            m_ColMenu3F  = new ListViewColumnMenu(this.lsvR3F);
            m_ColMenuBOX = new ListViewColumnMenu(this.lsvRBOX);
            m_ColMenuLOG = new ListViewColumnMenu(this.lsvRLOG);
            m_ColMenuFLOW = new ListViewColumnMenu(this.lsvRFLOW);
            m_ColMenuMAG = new ListViewColumnMenu(this.lsvRMAG);
            m_ColMenuSEAM = new ListViewColumnMenu(this.lsvRSEAM);
            // @.처음에는 TIMESTAMP / LUGG NO / Message 만 보인다.
            foreach (ListViewColumnMenu m in new ListViewColumnMenu[] { m_ColMenu1F, m_ColMenu3F, m_ColMenuBOX, m_ColMenuLOG, m_ColMenuFLOW, m_ColMenuMAG, m_ColMenuSEAM })
                m.HideColumns(COL_THREAD, COL_COMMAND, COL_FILE, COL_FUNC);
            // @.유량(1F) / 매거진(3F) 탭은 별도 스레드가 읽기만 해서 보여 주는 분리 화면이라 보통 글자, 나머지 탭은 굵게 그린다.
            this.TABLOG.DrawMode = TabDrawMode.OwnerDrawFixed;
            this.TABLOG.ItemSize = new Size(88, 22);      // @.굵은 글자가 붙어 보이지 않게 탭을 넓힌다
            this.TABLOG.Padding = new Point(18, 3);      // @.굵은 글자가 탭 안에서 잘리지 않게 좌우 여백을 넓힌다 ("공통(LOG삭제/접수/랙투랙)" 같은 긴 이름용)
            this.TABLOG.DrawItem += new DrawItemEventHandler(TABLOG_DrawItem);
		}
		#endregion

		#region[Event]SYS_MAIN_Load
        // @.제목 줄의 맨 앞 이름 뒤에 빌드 시각을 끼운다. 제목은 길면 흘러가므로 끝에 붙이면 안 보인다.
        private static string PutBuildStamp(string strTitle)
        {
            string strStamp = BuildStampText();
            if (strStamp == "") return strTitle;
            int nB = strTitle.IndexOf(" [");
            return (nB > 0) ? strTitle.Insert(nB, strStamp) : strTitle + strStamp;
        }

        // @.제목에 빌드 시각을 붙인다. (2026-11-09) 실행파일 PE 헤더의 링크 시각이라 파일을 복사/압축해도 바뀌지 않는다.
        //   읽지 못하면 파일 수정 시각을 쓴다.
        private static string BuildStampText()
        {
            try
            {
                string strPath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                using (System.IO.FileStream fs = new System.IO.FileStream(strPath, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite))
                using (System.IO.BinaryReader br = new System.IO.BinaryReader(fs))
                {
                    fs.Position = 0x3C;
                    int nPe = br.ReadInt32();
                    fs.Position = nPe + 8;
                    uint uTs = br.ReadUInt32();
                    DateTime dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(uTs).ToLocalTime();
                    if (dt.Year >= 2020 && dt < DateTime.Now.AddDays(1))
                        return " [빌드 " + dt.ToString("yyyy-MM-dd HH:mm") + "]";
                }
                return " [빌드 " + System.IO.File.GetLastWriteTime(strPath).ToString("yyyy-MM-dd HH:mm") + "]";
            }
            catch { return ""; }
        }

		private void SYS_MAIN_Load(object sender, EventArgs e)
		{

            // @.유량(1F) / 매거진(3F) 분리 여부 (ENV_IOSCH.INI [SCH] SPLIT_TABS). N 이면 두 탭을 없애고 해당 스레드도 띄우지 않는다.
            cDefApp.GM_SPLIT_TABS = cDefApi.GsGetSplitTabs();
            if (!cDefApp.GM_SPLIT_TABS)
            {
                this.TABLOG.TabPages.Remove(this.tbRFLOW);
                this.TABLOG.TabPages.Remove(this.tbRMAG);
                this.TABLOG.TabPages.Remove(this.tbRSEAM);
            }

            //MainThread가 시작되었다는것을 나타내는 Bool값.
			cDefApp.GM_STAT_MAIN = true;

            //중복실행을 방지하는 함수.
            if (cCmLib.GfPrevInstance() == true)
            {
                cDefApp.GM_RE_START = true;
                Application.Exit();
            }

           // this.Text = Process.GetCurrentProcess().ProcessName;

            //설정파일 불러오기
#if ORACLE
            cDefApi.GsGetInitPorFileDB(ref cDefApp.GM_DB_PROVIDER, ref cDefApp.GM_DB_ALIAS, ref cDefApp.GM_DB_USERID, ref cDefApp.GM_DB_PASSWORD, ref cDefApp.GM_LOG_PATH, ref cDefApp.GM_FILENAME, ref m_strRtnMsg);
            m_StrConnecString = "Provider=" + cDefApp.GM_DB_PROVIDER + "; Data Source=" + cDefApp.GM_DB_ALIAS + "; User ID=" + cDefApp.GM_DB_USERID + "; Password =" + cDefApp.GM_DB_PASSWORD;
#endif
#if POSTGRESQL
            cDefApi.GsGetInitPorFilePDB(ref cDefApp.GM_PDB_IP, ref cDefApp.GM_PDB_PORT, ref cDefApp.GM_PDB_DATABASE, ref cDefApp.GM_PDB_USER, ref cDefApp.GM_PDB_USER_PW, ref cDefApp.GM_LOG_PATH, ref cDefApp.GM_FILENAME, ref m_strRtnMsg);
            m_StrConnecString = "Server=" + cDefApp.GM_PDB_IP + ";Port=" + cDefApp.GM_PDB_PORT + ";User ID=" + cDefApp.GM_PDB_USER + ";Password=" + cDefApp.GM_PDB_USER_PW + ";Database=" + cDefApp.GM_PDB_DATABASE + ";MaxPoolSize=50;SSL=false;";
#endif
#if SQL
            // MS-SQL 연결정보는 PostgreSQL과 동일하게 ENV_IOSCH.INI [P_DB] 에서 읽는다.
            //   IP=Server(예: localhost\SQLEXPRESS), DATABASE=DB명, USER/USER_PW=SQL 로그인
            cDefApi.GsGetInitPorFilePDB(ref cDefApp.GM_PDB_IP, ref cDefApp.GM_PDB_PORT, ref cDefApp.GM_PDB_DATABASE, ref cDefApp.GM_PDB_USER, ref cDefApp.GM_PDB_USER_PW, ref cDefApp.GM_LOG_PATH, ref cDefApp.GM_FILENAME, ref m_strRtnMsg);
            m_StrConnecString = "Server=" + cDefApp.GM_PDB_IP + ";Database=" + cDefApp.GM_PDB_DATABASE + ";User ID=" + cDefApp.GM_PDB_USER + ";Password=" + cDefApp.GM_PDB_USER_PW + ";";
#endif
            if (!cDefApp.GM_RE_START) PsTaskEvent(m_StrConnecString, "IO", "", "START");
            // @.1층 출고 : 결정대가 비어야 출발할지 (ENV_IOSCH.INI [1F_RET] DECIDE_WAIT, 기본 N)
            cDefApp.GM_RET_DECIDE_WAIT = cDefApi.GsGetRetDecideWait();
            chkRetDecideWait.Checked = cDefApp.GM_RET_DECIDE_WAIT;
            // @.체크박스는 기본으로 숨긴다. (ENV_IOSCH.INI [SCH] SHOW_RET_DECIDE_WAIT=Y 이면 보인다. 값은 숨겨도 그대로 적용된다)
            chkRetDecideWait.Visible = cDefApi.GsGetIniYN("SCH", "SHOW_RET_DECIDE_WAIT", false);
            // @.1층 출고 : 트랙 204 를 유량 제한에서 제외할지 (ENV_IOSCH.INI [1F_RET] EXCLUDE_204, 기본 N)
            cDefApp.GM_RET_EXCLUDE_204 = cDefApi.GsGetRetExclude204();
            chkRetExclude204.Checked = cDefApp.GM_RET_EXCLUDE_204;
            // @.출고 H/S 조건 제외 / 크레인 자동 에러 해제 / 크레인 자동 ACTIVE (ENV_IOSCH.INI [SC], 기본 모두 N)
            cDefApp.GM_RET_SKIP_HS    = cDefApi.GsGetIniYN("SC", "RET_SKIP_HS", false);
            cDefApp.GM_RET_HS_LEGACY  = cDefApi.GsGetIniYN("SC", "RET_HS_LEGACY", true);
            cDefApp.GM_SC_AUTO_RESET  = cDefApi.GsGetIniYN("SC", "AUTO_RESET", false);
            cDefApp.GM_SC_AUTO_ACTIVE = cDefApi.GsGetIniYN("SC", "AUTO_ACTIVE", false);
            // @.크레인 입고/출고 교대 (구 ECS 방식) : INI [SC] DISPATCH_ALT(기본 Y), DISPATCH_LOG(기본 N)
            cDefApp.GM_SC_ALTERNATE     = cDefApi.GsGetIniYN("SC", "DISPATCH_ALT", true);
            cDefApp.GM_SC_ALT_LOG = cDefApi.GsGetIniYN("SC", "DISPATCH_LOG", false);
            // @.랙투랙은 맨 뒤 (구 ECS 방식) : INI [SC] R2R_LAST(기본 Y)
            cDefApp.GM_R2R_LAST   = cDefApi.GsGetIniYN("SC", "R2R_LAST", true);
            chkRetSkipHs.Checked    = cDefApp.GM_RET_SKIP_HS;
            chkScAutoReset.Checked  = cDefApp.GM_SC_AUTO_RESET;
            chkScAutoActive.Checked = cDefApp.GM_SC_AUTO_ACTIVE;
            // @.화면 위쪽의 버전 날짜 글자(2021.01.30)는 기본으로 숨긴다. (ENV_IOSCH.INI [SCH] SHOW_VERSION_DATE=Y 이면 보인다)
            label1.Visible = cDefApi.GsGetIniYN("SCH", "SHOW_VERSION_DATE", false);

			//Main에서 동작중 상태를 나타내기위해 표시.
            // Scheduler 상태 LED (슬롯마다 하나 : picDbCn0 / 1 / 2)
            for (int slot = 0; slot < SCH_CNT; slot++)
            {
                PsEnsureSchLed(slot);   // @.디자이너에 없는 슬롯(1,2)의 LED 를 만든다
                if (cDefApp.GM_SPLIT_TABS || slot < 4)
                    SetVisable(pnlTop, slot, "picDbCn" + slot.ToString(), "Scheduler " + SCH_NAME[slot]);
                SetDisplay(pnlTop, slot, "picDbCn" + slot.ToString(), "D");

                // @.상태 표시를 눌러 스레드를 중지/시작할 수 있게 한다.
                PsHookSchClick(slot);
            }

            // @.INI 열기 버튼 (맨 처음 참조하는 INI 를 메모장으로 연다)
            //   상태 LED(PictureBox)를 모두 만든 뒤에 붙인다. 먼저 붙이면 아직 안 보이는 LED 자리를 빈 곳으로 보고 그 위에 놓인다.
            cIniOpener.Attach(this, cDefApp.GM_ENV_INI);

			PsSetMainTitle();   // @.타이틀에 시스템 구성정보 표시

			WrkThStart();   // @.스레드 시작
			Thread_Timer.Enabled = true;
		}
		#endregion

		#region Thread 동작상태를 가져온다.
		private void WrkThStart()
		{
			//크로스 스레드 검사 해제
			CheckForIllegalCrossThreadCalls = false;

            // @.층별 스케줄러 3개를 만들고 기동한다.
            m_Sch1F  = new cThread_SCH_1F (SCH_THGBN[0]);
            m_Sch3F  = new cThread_SCH_3F (SCH_THGBN[1]);
            m_SchBOX = new cThread_SCH_BOX(SCH_THGBN[2]);
            m_SchLOG = new cThread_LOG    (SCH_THGBN[3]);
            m_SchFLOW = new cThread_FLOW  (SCH_THGBN[4]);
            m_SchMAG = new cThread_MAG    (SCH_THGBN[5]);
            m_SchSEAM = new cThread_SEAM  (SCH_THGBN[6]);

            // @.슬롯별 사용여부를 INI 에서 읽는다. (키가 없으면 Y = 기존 동작)
            for (int slot = 0; slot < SCH_CNT; slot++)
                m_bSchUse[slot] = cDefApi.GsGetSchUse(SCH_USEKEY[slot]);
            if (!cDefApp.GM_SPLIT_TABS) { m_bSchUse[4] = false; m_bSchUse[5] = false; m_bSchUse[6] = false; }
            cDefApp.GM_USE_SEAM = m_bSchUse[6];     // @.이음새 로그를 이음새 탭으로 보낼지 (아니면 각 층 탭에 그대로)

            m_Sch1F.ConnectionString  = m_StrConnecString;
            m_Sch3F.ConnectionString  = m_StrConnecString;
            m_SchBOX.ConnectionString = m_StrConnecString;
            m_SchLOG.ConnectionString = m_StrConnecString;
            m_SchFLOW.ConnectionString = m_StrConnecString;
            m_SchMAG.ConnectionString = m_StrConnecString;
            m_SchSEAM.ConnectionString = m_StrConnecString;

            m_Sch1F.callPsMsgView  = new PsMsgView(PsMsgView);
            m_Sch3F.callPsMsgView  = new PsMsgView(PsMsgView);
            m_SchBOX.callPsMsgView = new PsMsgView(PsMsgView);
            m_SchLOG.callPsMsgView = new PsMsgView(PsMsgView);
            m_SchFLOW.callPsMsgView = new PsMsgView(PsMsgView);
            m_SchMAG.callPsMsgView = new PsMsgView(PsMsgView);
            m_SchSEAM.callPsMsgView = new PsMsgView(PsMsgView);

            for (int slot = 0; slot < SCH_CNT; slot++)
            {
                int thGbn = SCH_THGBN[slot];

                // Scheduler 로그 큐 및 로깅 스레드 초기화
                cDefApp.m_LogQ[thGbn] = new Queue<LogParam>();
                m_thLogging[thGbn] = new cLogThread(cDefApp.GM_LOG_PATH
                                                  , cDefApp.GM_FILENAME + getFileName(thGbn)
                                                  , thGbn);

                // @.INI 에서 N 인 슬롯은 기동하지 않고 수동 중지로 둔다.
                //   (Thread_Tick 이 수동 중지 슬롯은 되살리지 않는다)
                if (m_bSchUse[slot] == false)
                {
                    SetSchStop(slot, true);
                    if (!cDefApp.GM_SPLIT_TABS && slot >= 4) continue;     // 분리하지 않는 모드 : 조용히 건너뛴다
                    SetDisplay(pnlTop, slot, "picDbCn" + slot.ToString(), "D");
                    PsMsgViewMain("[설정 중지] " + SCH_NAME[slot] + " 스레드는 ENV_IOSCH.INI [SCH] "
                                + SCH_USEKEY[slot] + "=N 이라 기동하지 않습니다.", slot);
                    continue;
                }

                StartSchThread(slot);
            }

		}
		#endregion

		/*
		 * 화면 상태 표시 관련
		 */
		#region SetVisable, SetDisplay
		/*
         * 슬롯의 상태 LED 를 준비한다.
         *
         *   디자이너에는 picDbCn0 하나만 있으므로, 통합판에서 늘어난 슬롯(1,2)의
         *   PictureBox 는 여기서 만들어 pnlTop 에 붙인다. 이름 규칙은 picDbCn{slot}.
         */
        private void PsEnsureSchLed(int slot)
        {
            Panel pnl = pnlTop;
            if (m_Maindefine.PfCtlFind(ref pnl, "picDbCn" + slot.ToString()) != null) return;

            PictureBox pic = new System.Windows.Forms.PictureBox();
            pic.Location = new System.Drawing.Point(12 + (24 * slot), 18);
            pic.Name = "picDbCn" + slot.ToString();
            pic.Size = new System.Drawing.Size(18, 24);
            pic.SizeMode = System.Windows.Forms.PictureBoxSizeMode.StretchImage;
            pic.TabIndex = 813 + slot;
            pic.TabStop = false;
            pic.Tag = "S";
            pic.Visible = false;
            pnlTop.Controls.Add(pic);
        }

        // @.스레드 제어 알림을 화면 로그에 남긴다. (PsMsgView 의 인자를 채워 부르는 얇은 껍데기)
        private void PsMsgViewMain(string pMsg, int slot,
                                   [CallerFilePath] string strFile = "",
                                   [CallerMemberName] string strFunc = "")
        {
            try
            {
                PsMsgView(pMsg, SCH_NAME[slot], "", "", SCH_THGBN[slot], cDefApp.eLogMsgType.MSG_IMP, strFile, strFunc);
            }
            catch { }
        }

		private void SetVisable(Panel obj, int ii, string ctrName, string tipname)
		{
			Control ctrl;
			PictureBox FindPictureBox = null;

			ctrl = m_Maindefine.PfCtlFind(ref obj, ctrName);
			if (ctrl == null)
			{
				return;
			}

			FindPictureBox = ctrl as PictureBox;
			this.ToolTip.SetToolTip(FindPictureBox, tipname);
			FindPictureBox.Visible = true;
		}
		private void SetDisplay(Panel obj, int ii, string ctrName, params string[] opt)
		{
			Control ctrl;
			PictureBox FindPictureBox = null;


			ctrl = m_Maindefine.PfCtlFind(ref obj, ctrName);
			if (ctrl == null)
			{
				return;
			}

			FindPictureBox = ctrl as PictureBox;

			if (opt.Length == 1)
				PfSetStatImgView(FindPictureBox, opt[0]);
			else
				PfSetStatImgView(FindPictureBox, opt[0], opt[1]);
		}
		private void SetDisplay(Panel obj,int ii, string ctrName, string opt)
		{
			Control ctrl;
			PictureBox FindPictureBox = null;

			ctrl = m_Maindefine.PfCtlFind(ref obj, ctrName);
			if (ctrl == null)
			{
				return;
			}

			FindPictureBox = ctrl as PictureBox;

			PfSetStatImgView(FindPictureBox, opt);
		}
		#endregion SetVisable, SetDisplay

		/*
         * Thread Timer
         */
		#region Thread_Tick
		private void Thread_Tick(object sender, EventArgs e)
		{
			Thread_Timer.Enabled = false;
			Thread_Timer.Interval = 5000;

			try
			{
				#region IOTASK
                for (int slot = 0; slot < SCH_CNT; slot++)
                {
                    int thGbn = SCH_THGBN[slot];
                    string picName = "picDbCn" + slot.ToString();

                    /*
                     * 중지 지시가 선 슬롯은 재기동하지 않는다.
                     * (이 검사가 없으면 어떤 중지도 5초 안에 자동 재기동으로 무효화된다)
                     */
                    if (GetSchStop(slot))
                    {
                        if (GetSchThread(slot) == null)
                            SetDisplay(pnlTop, slot, picName, "D");   // 중지 완료
                        continue;
                    }

                    Thread th = GetSchThread(slot);
                    if (th == null || !th.IsAlive)
                    {
                        //@@.스레드 상태표시[C:동작중, T:시도, D:중지]
                        SetDisplay(pnlTop, slot, picName, "T");

                        // @.죽은 스레드는 되살린다. (기존 감시견 동작 유지)
                        if (th == null) StartSchThread(slot);
                    }
                    else
                    {
                        SetDisplay(pnlTop, slot, picName, "C");
                    }

                    // Scheduler 로깅 스레드 기동
                    if (m_thLogging[thGbn] != null && m_thLogging[thGbn].m_thThread == null)
                    {
                        m_thLogging[thGbn].m_thThread = new Thread(m_thLogging[thGbn].LogQueThread);
                        m_thLogging[thGbn].m_thThread.IsBackground = true;
                        m_thLogging[thGbn].m_thThread.Start();
                        Thread.Sleep(10);
                    }
                }
				#endregion

                long mem = GC.GetTotalMemory(true);
                Console.WriteLine("MAIN-Current Memory : {0}", mem);
                //GC.Collect(0, GCCollectionMode.Forced);

			}
			catch (Exception ex)
			{
			}

			//다시 타이머 Enable을 true로 한다.
			Thread_Timer.Enabled = true;
		}
		#endregion Thread_Tick

        public string getFileName(int nThNo)
        {
            string strLogName = "";

            switch (nThNo)
            {
                //case (int) cDefApp.eThGbn.R_GR01:
                //    strLogName = "RETRY_JOB";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR01:
                //    strLogName = "CONVEYOR1F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR02:
                //    strLogName = "CONVEYOR2F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR03:
                //    strLogName = "CONVEYOR3F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR04:
                //    strLogName = "CONVEYOR4F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR05:
                //    strLogName = "CONVEYOR5F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR06:
                //    strLogName = "CONVEYOR6F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR07:
                //    strLogName = "CONVEYOR7F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR08:
                //    strLogName = "CONVEYOR8F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR09:
                //    strLogName = "CONVEYOR9F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR10:
                //    strLogName = "CONVEYOR10F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR11:
                //    strLogName = "CONVEYOR11F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR12:
                //    strLogName = "CONVEYOR12F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR13:
                //    strLogName = "CONVEYOR13F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR14:
                //    strLogName = "CONVEYOR14F";
                //    break;
                //case (int)cDefApp.eThGbn.CV_GR15:
                //    strLogName = "CONVEYOR15F";
                //    break;
                //case (int)cDefApp.eThGbn.SC_GR22:
                //    strLogName = "STACKER CRANE";
                //    break;
                case (int)cDefApp.eThGbn.SCH_GR01:
                    strLogName = "SCHEDULER";
                    break;
                case (int)cDefApp.eThGbn.SCH_GR04:
                    strLogName = "LOGDEL";
                    break;
                case (int)cDefApp.eThGbn.SCH_GR05:
                    strLogName = "FLOW1F";
                    break;
                case (int)cDefApp.eThGbn.SCH_GR06:
                    strLogName = "MAG3F";
                    break;
                case (int)cDefApp.eThGbn.SCH_GR07:
                    strLogName = "SEAM";
                    break;
                default:
                    strLogName = "NO_DEFINE";
                    break;
            }

            return strLogName;
        }

		#region[Method] @@@.스레드 상태를 화면에 표시
		private bool PfSetStatImgView(PictureBox pPic,
										  string pStatSkt,
										  string pStatOp)
		{
			// @.Stat Connection : C:연결, T:시도, D:비연결
			// @.Stat Operation : N:정상, W:대기, E:에러
			try
			{
				switch (pStatSkt + pStatOp)
				{
					case "CN": if (pPic.Tag.ToString() != "0") pPic.Image = this.imgLstStat.Images[0]; pPic.Tag = "0"; break;
					case "CW": if (pPic.Tag.ToString() != "1") pPic.Image = this.imgLstStat.Images[1]; pPic.Tag = "1"; break;
					case "CE": if (pPic.Tag.ToString() != "2") pPic.Image = this.imgLstStat.Images[2]; pPic.Tag = "2"; break;
					case "TN": if (pPic.Tag.ToString() != "3") pPic.Image = this.imgLstStat.Images[3]; pPic.Tag = "3"; break;
					case "TW": if (pPic.Tag.ToString() != "4") pPic.Image = this.imgLstStat.Images[4]; pPic.Tag = "4"; break;
					case "TE": if (pPic.Tag.ToString() != "5") pPic.Image = this.imgLstStat.Images[5]; pPic.Tag = "5"; break;
					case "DN": if (pPic.Tag.ToString() != "6") pPic.Image = this.imgLstStat.Images[6]; pPic.Tag = "6"; break;
					case "DW": if (pPic.Tag.ToString() != "7") pPic.Image = this.imgLstStat.Images[7]; pPic.Tag = "7"; break;
					case "DE": if (pPic.Tag.ToString() != "8") pPic.Image = this.imgLstStat.Images[8]; pPic.Tag = "8"; break;
					default: break;
				}
				return true;
			}
			catch (Exception ex)
			{
				string msg;
				msg = ex.Message;
			}
			return false;
		}
		#endregion

		// @.상태 LED 그림. 유량(1F) / 매거진(3F) 슬롯(picDbCn4, picDbCn5)은 읽기만 하는 분리 화면이라 다른 색보다 연한 그림을 쓴다.
		//   (녹색 / 노랑 / 빨강 모두 흰색과 섞어 연하게)
		private Image[] m_imgLedLight = null;
		private Image GetStatLedImage(PictureBox pPic, int nIdx)
		{
			bool bLight = (pPic.Name == "picDbCn4" || pPic.Name == "picDbCn5" || pPic.Name == "picDbCn6");
			if (!bLight) return this.ImgLstBkgStat.Images[nIdx];

			if (m_imgLedLight == null)
			{
				Image[] arr = new Image[this.ImgLstBkgStat.Images.Count];
				for (int i = 0; i < arr.Length; i++)
				{
					Bitmap bmp = new Bitmap(this.ImgLstBkgStat.Images[i]);
					for (int y = 0; y < bmp.Height; y++)
					{
						for (int x = 0; x < bmp.Width; x++)
						{
							Color c = bmp.GetPixel(x, y);
							if (c.A == 0) continue;
							// 흰색 쪽으로 55% 섞는다
							int r = c.R + (255 - c.R) * 55 / 100;
							int g = c.G + (255 - c.G) * 55 / 100;
							int b = c.B + (255 - c.B) * 55 / 100;
							bmp.SetPixel(x, y, Color.FromArgb(c.A, r, g, b));
						}
					}
					arr[i] = bmp;
				}
				m_imgLedLight = arr;
			}
			return m_imgLedLight[nIdx];
		}

		#region[Method] @@@.DB연결 상태를 화면에 표시
		private bool PfSetStatImgView(PictureBox pPic,
									  string pStatDbCn)
		{
			// @.Stat Connection : C:연결, T:시도, D:비연결

			try
			{
				switch (pStatDbCn)
				{
					case "C": if (pPic.Tag.ToString() != "0") pPic.Image = GetStatLedImage(pPic, 0); pPic.Tag = "0"; break;
					case "T": if (pPic.Tag.ToString() != "1") pPic.Image = GetStatLedImage(pPic, 1); pPic.Tag = "1"; break;
					case "D": if (pPic.Tag.ToString() != "2") pPic.Image = GetStatLedImage(pPic, 2); pPic.Tag = "2"; break;
					default: break;
				}

				return true;
			}
			catch (Exception ex)
			{
				string msg;
				msg = ex.Message;
			}
			return false;
		}
		#endregion

		#region@@@.ListView에 로그[PsMsgView();]
		// @@@.대리자 선언
		delegate void DelegateListViewItem(ListViewItem item, int nId);

		// @@@.Client 메세지 Listview Invoke 선언
		private void PsSetMsg(ListViewItem item,int nId)
		{
			try
			{
				// @.스레드마다 자기 탭의 리스트뷰로 보낸다.
				//   예전에는 SCH_GR01(1층)만 넣어 두어 3층/BOX 로그가 그냥 버려졌다.
				string strCtrlName = GetLogCtrlName(nId);

				Control Ctrl = m_Maindefine.PfCtlFind1(splitContainer1.Panel1, strCtrlName);

				if (Ctrl == null) return;

				ListView lstView = (ListView)Ctrl;

				if (lstView.InvokeRequired == true)
				{
					DelegateListViewItem d = new DelegateListViewItem(this.PsSetMsg); // SetListview
					this.Invoke(d, item, nId);
				}
				else
				{
                    
					item.Tag = ++m_nLogSeq;                  // 들어온 순서 (정렬을 풀 때 / 오래된 줄을 지울 때 쓴다)
					lstView.Items.Add(item);
					if (lstView.Items.Count > 500)
					{
						RemoveOldestLog(lstView);
					}
					ReapplyLogSort(lstView);
					if (this.chkShow.Checked == true)
					{
						lstView.EnsureVisible(lstView.Items.Count - 1);
					}
				}
				return;
			}
			catch (Exception ex)
			{
				//MessageBox.Show(ex.Message);
			}
		}

		// ───────────────────────────────────────────────────────────────
		// 로그 리스트 헤더 클릭 정렬
		//   같은 열을 누를 때마다 오름차순(▲) -> 내림차순(▼) -> 정렬 없음(들어온 순) 으로 돈다.
		//   정렬 중에도 새 로그가 들어오면 그 순서를 지켜 끼워 넣는다. 500줄을 넘으면 정렬과 상관없이 가장 오래된 줄을 지운다.
		//   LUGG NO 열은 숫자로, 나머지는 글자로 비교한다.
		// ───────────────────────────────────────────────────────────────
		private long m_nLogSeq = 0;
		private readonly Dictionary<ListView, int[]> m_dicLogSort = new Dictionary<ListView, int[]>();   // [0]=열, [1]=0 없음/1 오름/2 내림

		private sealed class LogRowSorter : System.Collections.IComparer
		{
			private readonly int m_nCol, m_nDir;
			public LogRowSorter(int nCol, int nDir) { m_nCol = nCol; m_nDir = nDir; }
			public int Compare(object a, object b)
			{
				ListViewItem x = (ListViewItem)a, y = (ListViewItem)b;
				if (m_nCol < 0) return ((long)x.Tag).CompareTo((long)y.Tag);   // 정렬 없음 = 들어온 순
				int nRet;
				if (m_nCol == COL_LUGG)
				{
					long lx, ly;
					bool bx = long.TryParse(x.SubItems[m_nCol].Text, out lx);
					bool by = long.TryParse(y.SubItems[m_nCol].Text, out ly);
					if (bx != by) return bx ? -1 : 1;             // 번호가 없는 줄은 방향과 상관없이 뒤로
					nRet = bx ? lx.CompareTo(ly) : 0;
				}
				else
				{
					nRet = string.CompareOrdinal(x.SubItems[m_nCol].Text, y.SubItems[m_nCol].Text);
				}
				if (nRet == 0) nRet = ((long)x.Tag).CompareTo((long)y.Tag);   // 같으면 들어온 순
				return (m_nDir == 2) ? -nRet : nRet;
			}
		}

		private void LogList_ColumnClick(object sender, ColumnClickEventArgs e)
		{
			ListView lv = sender as ListView;
			if (lv == null) return;

			int[] st;
			if (m_dicLogSort.TryGetValue(lv, out st) == false) { st = new int[] { -1, 0 }; m_dicLogSort[lv] = st; }

			if (st[0] != e.Column) { st[0] = e.Column; st[1] = 1; }
			else st[1] = (st[1] + 1) % 3;

			ApplyLogSort(lv);
		}

		private void ApplyLogSort(ListView lv)
		{
			int[] st;
			if (m_dicLogSort.TryGetValue(lv, out st) == false) return;

			// 머리글의 화살표 : 눌린 열만 표시한다.
			foreach (ColumnHeader ch in lv.Columns)
			{
				string strBase = ch.Text.Replace(" ▲", "").Replace(" ▼", "");
				if (ch.Index == st[0] && st[1] == 1) strBase += " ▲";
				else if (ch.Index == st[0] && st[1] == 2) strBase += " ▼";
				if (ch.Text != strBase) ch.Text = strBase;
			}

			lv.BeginUpdate();
			try
			{
				// 정렬 없음 = 들어온 순(번호 오름차순)
				lv.ListViewItemSorter = (st[1] == 0) ? new LogRowSorter(-1, 1) : new LogRowSorter(st[0], st[1]);
				lv.Sort();
				lv.ListViewItemSorter = null;
			}
			finally { lv.EndUpdate(); }
		}

		private void ReapplyLogSort(ListView lv)
		{
			int[] st;
			if (m_dicLogSort.TryGetValue(lv, out st) && st[1] != 0) ApplyLogSort(lv);
		}

		private static void RemoveOldestLog(ListView lv)
		{
			int nIdx = 0; long nMin = long.MaxValue;
			for (int i = 0; i < lv.Items.Count; i++)
			{
				object tag = lv.Items[i].Tag;
				if (tag is long && (long)tag < nMin) { nMin = (long)tag; nIdx = i; }
			}
			lv.Items.RemoveAt(nIdx);
		}

		// @.메시지 안의 작업번호("[작업번호:1234]", "작업번호 1234")를 뽑아 LUGG NO 열에 보여 준다. 없으면 빈칸.
		private static readonly System.Text.RegularExpressions.Regex s_reLugg =
			new System.Text.RegularExpressions.Regex(@"작업번호\s*[:：=]?\s*(\d+)", System.Text.RegularExpressions.RegexOptions.Compiled);
		private static string LuggNoOf(string strMsg)
		{
			if (string.IsNullOrEmpty(strMsg)) return "";
			System.Text.RegularExpressions.Match m = s_reLugg.Match(strMsg);
			return m.Success ? m.Groups[1].Value : "";
		}

		// @.[CallerFilePath] 는 빌드한 PC 의 전체 경로다. 열에는 파일 이름만 남긴다.
		private static string ShortFileName(string strPath)
		{
			if (string.IsNullOrEmpty(strPath)) return "";

			int nPos = strPath.LastIndexOfAny(new char[] { '\\', '/' });
			return (nPos < 0) ? strPath : strPath.Substring(nPos + 1);
		}

        // @.탭 글자 그리기 : 일하는 스레드의 탭(1층/3층/BOX/LOG삭제)은 굵게, 읽기만 해서 보여 주는 분리 화면(유량(1F)/매거진(3F))은 보통 글자
        //   (회색은 "꺼진 탭"처럼 보여 헷갈려서 굵기로 구분한다)
        private void TABLOG_DrawItem(object sender, DrawItemEventArgs e)
        {
            try
            {
                TabControl tc = (TabControl)sender;
                TabPage pg = tc.TabPages[e.Index];
                bool bSel = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
                bool bMonitor = (pg == this.tbRFLOW || pg == this.tbRMAG || pg == this.tbRSEAM);
                Color clrBack = bSel ? SystemColors.Window : SystemColors.Control;
                using (SolidBrush br = new SolidBrush(clrBack)) e.Graphics.FillRectangle(br, e.Bounds);
                using (Font fnt = new Font(e.Font, bMonitor ? FontStyle.Regular : FontStyle.Bold))
                {
                    TextRenderer.DrawText(e.Graphics, pg.Text, fnt, e.Bounds, SystemColors.ControlText,
                                          TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                }
            }
            catch { }
        }
		// @.스레드 구분 -> 그 스레드의 로그 리스트뷰 이름
		private string GetLogCtrlName(int nId)
		{
			if (nId == (int)cDefApp.eThGbn.SCH_GR01) return "lsvR";
			if (nId == (int)cDefApp.eThGbn.SCH_GR02) return "lsvR3F";
			if (nId == (int)cDefApp.eThGbn.SCH_GR03) return "lsvRBOX";
			if (nId == (int)cDefApp.eThGbn.SCH_GR04) return "lsvRLOG";
			if (nId == (int)cDefApp.eThGbn.SCH_GR05) return "lsvRFLOW";
			if (nId == (int)cDefApp.eThGbn.SCH_GR06) return "lsvRMAG";
			if (nId == (int)cDefApp.eThGbn.SCH_GR07) return "lsvRSEAM";
			return "";
		}

		private void PsMsgView(string pMsg,
							   string pObjID,
							   string pCommTyp,
							   string pTgm,
							   int nId,
				  cDefApp.eLogMsgType pMsgTyp,
							   string strFile,
							   string strFunc)
		{
			try
			{

				if (chkStopLog.Checked) return;

				cDefApp.stutLogMsgInfo LogMsg;
				LogMsg.Time = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss:ffffff");
				LogMsg.MsgTyp = pMsgTyp.ToString();
				LogMsg.ID = pObjID;
				LogMsg.Com = pCommTyp;
				LogMsg.File = ShortFileName(strFile);
				LogMsg.Func = strFunc;
				LogMsg.Msg = pMsg;
				LogMsg.Tgm = pTgm;
				if (chkStopLog.Checked) return;
				ListViewItem vItem = new ListViewItem(LogMsg.Time, 0);
				vItem.SubItems.Add(LogMsg.ID);
				vItem.SubItems.Add(LogMsg.Com);
				vItem.SubItems.Add(LogMsg.File);
				vItem.SubItems.Add(LogMsg.Func);
				vItem.SubItems.Add(LuggNoOf(LogMsg.Msg));
				vItem.SubItems.Add(LogMsg.Msg);
				vItem.SubItems.Add(LogMsg.Tgm);

				switch (pMsgTyp)
				{
					case cDefApp.eLogMsgType.MSG_IMP: vItem.BackColor = Color.YellowGreen; vItem.ForeColor = Color.White; break;
					case cDefApp.eLogMsgType.MSG_ERR: vItem.BackColor = Color.Red; vItem.ForeColor = Color.White; break;
					case cDefApp.eLogMsgType.MSG_BLUE: vItem.BackColor = Color.SkyBlue; vItem.ForeColor = Color.Black; break;
					case cDefApp.eLogMsgType.MSG_ORANGE: vItem.BackColor = Color.Orange; vItem.ForeColor = Color.Black; break;
					default: vItem.BackColor = Color.White; vItem.ForeColor = Color.Black; break;
				}

				// 전용 스레드가 낸 로그는 굵은 글씨로 보여 층 스레드 본체의 로그와 구분한다.
				//   [지시] = 지시 전용 스레드 (파랑 계열),  [도착] = 도착 검사 전용 스레드 (초록 계열)
				//   일반 메시지는 글자색도 바꾼다(바탕색은 그대로). 오류/중요/파랑/주황 메시지는 원래 색을 지키고 굵게만 한다.
				bool bCmdTag = (pMsg != null && pMsg.StartsWith("[지시]"));
				bool bArvTag = (pMsg != null && pMsg.StartsWith("[도착]"));
				if (bCmdTag || bArvTag)
				{
					if (m_fontWorkerLog == null) m_fontWorkerLog = new Font(this.lsvR.Font, FontStyle.Bold);
					vItem.Font = m_fontWorkerLog;
					if (pMsgTyp != cDefApp.eLogMsgType.MSG_IMP && pMsgTyp != cDefApp.eLogMsgType.MSG_ERR &&
					    pMsgTyp != cDefApp.eLogMsgType.MSG_BLUE && pMsgTyp != cDefApp.eLogMsgType.MSG_ORANGE)
					{
						vItem.ForeColor = bCmdTag ? Color.FromArgb(0, 51, 170)    : Color.FromArgb(0, 100, 40);
					}
				}

				this.PsSetMsg(vItem, nId);

				return;

			}
			catch (Exception ex)
			{
				//MessageBox.Show(ex.Message);
			}
		}
		#endregion

		private Font m_fontWorkerLog = null;   // 전용 스레드 로그용 굵은 글꼴

		#region[Event]btnDelLog_Click
		private void btnDelLog_Click(object sender, EventArgs e)
		{
            // Scheduler 로그 CLEAR 처리. (탭 3개 모두)
            this.lsvR.Items.Clear();
            this.lsvR3F.Items.Clear();
            this.lsvRBOX.Items.Clear();
            this.lsvRLOG.Items.Clear();
            this.lsvRFLOW.Items.Clear();
            this.lsvRMAG.Items.Clear();
            this.lsvRSEAM.Items.Clear();
            this.txtMsg.Text = "";
		}
		#endregion

		#region[Event]chkRetDecideWait_CheckedChanged
        /*
         * 1층 출고 : 결정대가 비어야 대기대에서 출발 (추가 제한)
         *
         *   끔(기본) : 결정대 상태를 보지 않고 대기대 자신의 조건으로만 출발시킨다.
         *              대기대는 크레인 출고 H/S 바로 다음 트랙이라, 붙잡아 두면
         *              크레인이 출고 H/S 를 못 비워 다음 출고를 시작하지 못한다.
         *              루프 화물 수는 1층 출고 유량 제한이 따로 맡는다.
         *   켬     : 출고위치 결정대(트랙 232)가 비어 있고 그리로 가는 화물이
         *            없을 때만 출발시킨다. 결정대 앞에 줄 서는 것을 원치 않는
         *            현장에서 쓴다.
         *
         *   바꾸면 바로 반영되고 ENV_IOSCH.INI 에 남아 다음 기동에도 이어진다.
         */
		private void chkRetDecideWait_CheckedChanged(object sender, EventArgs e)
		{
            cDefApp.GM_RET_DECIDE_WAIT = chkRetDecideWait.Checked;
            cDefApi.GsSetRetDecideWait(cDefApp.GM_RET_DECIDE_WAIT);

            PsMsgViewMain("1층 출고 : 결정대가 비어야 출발 = "
                          + (cDefApp.GM_RET_DECIDE_WAIT ? "켬" : "끔"), 0);
		}
		#endregion

		#region[Event]chkRetExclude204_CheckedChanged
        /*
         * 트랙 204 유량 제한 제외
         *
         *   켬 : 204(중간 도착대 #1)의 화물은 1층 출고 유량 제한에 걸리지 않고 유량 집계에서도 빠진다.
         *        204 는 물리적으로 204 -> 233 -> 205 -> 206 으로 이어져 출고 루프(결정대 232)와 상관이 없다.
         *   끔(기본) : 원본 ECS 와 같이 다른 대기대와 같은 유량 제한을 받는다.
         *   바꾸면 바로 반영되고 ENV_IOSCH.INI [1F_RET] EXCLUDE_204 에 남아 다음 기동에도 이어진다.
         */
		private void chkRetExclude204_CheckedChanged(object sender, EventArgs e)
		{
            cDefApp.GM_RET_EXCLUDE_204 = chkRetExclude204.Checked;
            cDefApi.GsSetRetExclude204(cDefApp.GM_RET_EXCLUDE_204);

            PsMsgViewMain("트랙 204 유량 제한 제외 = "
                          + (cDefApp.GM_RET_EXCLUDE_204 ? "켬" : "끔"), 0);
		}
		#endregion

		#region[Event]chkRetSkipHs / chkScAutoReset / chkScAutoActive
        /*
         * 출고 H/S 조건 제외 : 켬이면 크레인 출고 지시에서 출고 H/S(컨베이어) 조건을 보지 않는다. (1층/3층 공통)
         * 크레인 자동 에러 해제 : 켬이면 오류인 크레인에 5초마다 ERROR RESET 을 지시한다. (오류가 풀리면 그침)
         * 크레인 자동 ACTIVE : 켬이면 STOP 인 크레인에 5초마다 ACTIVE 를 지시한다. (ACTIVE 가 되면 그침)
         *   셋 다 바꾸면 바로 반영되고 ENV_IOSCH.INI [SC] 에 남아 다음 기동에도 이어진다. 자동 지시는 공통 스레드가 한다.
         */
		private void chkRetSkipHs_CheckedChanged(object sender, EventArgs e)
		{
            cDefApp.GM_RET_SKIP_HS = chkRetSkipHs.Checked;
            cDefApi.GsSetIniYN("SC", "RET_SKIP_HS", cDefApp.GM_RET_SKIP_HS);
            PsMsgViewMain("출고 H/S 조건 제외 = " + (cDefApp.GM_RET_SKIP_HS ? "켬 (크레인 출고 지시에서 출고 H/S 조건을 보지 않음. 단 H/S 일시정지는 계속 봄)" : "끔"), 0);
		}
		private void chkScAutoReset_CheckedChanged(object sender, EventArgs e)
		{
            cDefApp.GM_SC_AUTO_RESET = chkScAutoReset.Checked;
            cDefApi.GsSetIniYN("SC", "AUTO_RESET", cDefApp.GM_SC_AUTO_RESET);
            PsMsgViewMain("크레인 자동 에러 해제 = " + (cDefApp.GM_SC_AUTO_RESET ? "켬 (오류인 크레인에 5초마다 RESET)" : "끔"), 0);
		}
		private void chkScAutoActive_CheckedChanged(object sender, EventArgs e)
		{
            cDefApp.GM_SC_AUTO_ACTIVE = chkScAutoActive.Checked;
            cDefApi.GsSetIniYN("SC", "AUTO_ACTIVE", cDefApp.GM_SC_AUTO_ACTIVE);
            PsMsgViewMain("크레인 자동 ACTIVE = " + (cDefApp.GM_SC_AUTO_ACTIVE ? "켬 (STOP 인 크레인에 5초마다 ACTIVE)" : "끔"), 0);
		}
		#endregion

		#region 종료
		private void tsbEnd_Click(object sender, EventArgs e)
		{
			this.Close();
		}

        // @.TASK start/stop record : LOG\<TASK>_MMdd.log + EVENT_LOG (MC_TYP=TASK, CMD_STA=START/STOP). Best effort, failures are ignored.
        private void PsTaskEvent(string strConn, string strTask, string strWh, string strEvt)
        {
            DateTime dtNow = DateTime.Now;
            string strPc = Environment.MachineName;
            int nPid = System.Diagnostics.Process.GetCurrentProcess().Id;
            // 1) file log : <run folder>\LOG\<TASK>_MMdd.log (one file per day, e.g. 1119.log; reused after a year). Written first so it works even if the DB is down.
            try
            {
                string strDir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "LOG");
                System.IO.Directory.CreateDirectory(strDir);
                string strLine = dtNow.ToString("yyyy-MM-dd HH:mm:ss.fff") + "\t" + strEvt + "\t" + strTask + "\t" + strPc + "\tPID=" + nPid.ToString() + "\tWH=" + strWh + "\r\n";
                string strFile = System.IO.Path.Combine(strDir, strTask + "_" + dtNow.ToString("MMdd") + ".log");
                // same MMdd file from last year (last written on another day) is removed first, so a file never mixes two years
                if (System.IO.File.Exists(strFile) && System.IO.File.GetLastWriteTime(strFile).Date != dtNow.Date) System.IO.File.Delete(strFile);
                System.IO.File.AppendAllText(strFile, strLine, System.Text.Encoding.UTF8);
            }
            catch { }
            // 2) EVENT_LOG (ISSUE_DATE/INS_DT are DATE only, PK = WH_TYP + ISSUE_DATE + EVENT_SEQ, so the time goes into EVENT_SEQ/REMARKS)
            string strSeq = (strTask + "_" + strEvt + "_" + dtNow.ToString("HHmmssfff") + "_" + nPid.ToString()).Replace("'", "");
            if (strSeq.Length > 30) strSeq = strSeq.Substring(0, 30);
            string strRmk = (dtNow.ToString("yyyy-MM-dd HH:mm:ss") + " " + strPc + " PID=" + nPid.ToString() + " WH=" + strWh).Replace("'", "");
            if (strRmk.Length > 100) strRmk = strRmk.Substring(0, 100);
            string strSql = "INSERT INTO EVENT_LOG (WH_TYP, ISSUE_DATE, EVENT_SEQ, MC_TYP, MC_NO, CMD_STA, INS_DT, INS_USER_ID, REMARKS) VALUES ('SYS', CURRENT_DATE, '" + strSeq + "', 'TASK', '" + strTask + "', '" + strEvt + "', CURRENT_DATE, 'IO_TASK', '" + strRmk + "')";
#if POSTGRESQL
            try
            {
                using (Npgsql.NpgsqlConnection cn = new Npgsql.NpgsqlConnection(strConn + ";Timeout=3;"))
                {
                    cn.Open();
                    using (Npgsql.NpgsqlCommand cmd = cn.CreateCommand())
                    {
                        cmd.CommandText = strSql;
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            catch { }
#endif
        }

		private void SYS_MAIN_FormClosing(object sender, FormClosingEventArgs e)
		{
            if (cDefApp.GM_RE_START == false)
            {
                if (cDefApp.GM_STAT_MAIN == true)
                {
                    if (MessageBox.Show(this, "종료하시겠습니까?", "종료", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    {
                        PsTaskEvent(m_StrConnecString, "IO", "", "STOP");
                        LogManager.Shutdown();
                        cDefApp.GM_STAT_MAIN = false;
                        return;
                    }
                }
                e.Cancel = true;

                if (e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                }
                else
                {
                    return;
                }
            }
            else
            {
                MessageBox.Show(this, "프로그램 : IO_TASK_SEMI_FINISH \n프로그램이 이미 종료 중 입니다.", "IO_TASK_SEMI_FINISH");
                LogManager.Shutdown();
                cDefApp.GM_STAT_MAIN = false;
                return;
            }
		}
		#endregion

		//LIST VIEW를 클릭했을때 텍스트박스 하단에 표시하는것.
		private void lsvMsg_Click(object sender, EventArgs e)
		{
			try
			{
				Control Ctrl = m_Maindefine.PfCtlFind1(splitContainer1.Panel1, ((ListView)sender).Name);

				ListView LvCtrl = (ListView)Ctrl;

				this.txtMsg.Text = LvCtrl.SelectedItems[0].SubItems[COL_MSG].Text;
			}
			catch (Exception ex)
			{
				string msg = ex.Message;
			}
		}
	}
}