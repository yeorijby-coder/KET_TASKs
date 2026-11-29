//최초작성자	: BASE(이길문)
//작성일		: 20160829
//화면개요   : ECS송수신 MAIN폼
//수정이력   : 01. 20161228 이길문 창고정보Get추가
//             02. 20170918 권혁찬 VB -> C# 변환작업. 
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

using System.Threading;
using System.Net;
using System.Collections;
using Microsoft.VisualBasic;
using System.Drawing.Drawing2D;

namespace TSK_HostCom
{
	public partial class frmMain : Form
	{
		// @.로그 열 보이기/숨기기
		private ListViewColumnMenu m_ColMenuClient;
		private ListViewColumnMenu m_ColMenuServer;

		public frmMain()
		{
			InitializeComponent();

			// @.로그 헤더를 오른쪽 클릭하면 열을 켜고 끌 수 있다.
			m_ColMenuClient = new ListViewColumnMenu(this.lsvMsgClient);
			m_ColMenuServer = new ListViewColumnMenu(this.lsvMsgServer);

            //this.Paint += new System.Windows.Forms.PaintEventHandler(this.frmMain_Gradient);
            //this.pnlTop.Paint += new System.Windows.Forms.PaintEventHandler(this.pnlTop_Gradient);
            this.pnlMsg.Paint += new System.Windows.Forms.PaintEventHandler(this.pnlMsg_Gradient);
            this.pnlMsg2.Paint += new System.Windows.Forms.PaintEventHandler(this.pnlMsg2_Gradient);
        }

        // 판넬들에 덮여서 안보임
        /*
        private void frmMain_Gradient(object sender, PaintEventArgs e)
        {
            LinearGradientBrush br = new LinearGradientBrush(this.ClientRectangle,
                                                                Color.FromArgb(129, 156, 203),
                                                                Color.FromArgb(204, 218, 243),
                                                                0,
                                                                false);
            e.Graphics.FillRectangle(br, this.ClientRectangle);
        }
        //*/

        //Color startColor = Color.FromArgb();
        //Color middleColor = Color.FromArgb();
        //Color endColor = Color.FromArgb();
        Color color1 = Color.FromArgb(129, 156, 203);
        Color color2 = Color.FromArgb(204, 218, 243);


        private void pnlTop_Gradient(object sender, PaintEventArgs e)
        {
            LinearGradientBrush br = new LinearGradientBrush(this.ClientRectangle,
                                                             Color.FromArgb(129, 156, 203),
                                                             Color.FromArgb(204, 218, 243),
                                                             0,
                                                             false);
            ColorBlend cb = new ColorBlend();
            cb.Positions = new[] { 0, 1 / 2f, 1 };
            cb.Colors = new[] { color1, color2, color1};
            br.InterpolationColors = cb;

            e.Graphics.FillRectangle(br, this.ClientRectangle);         
        }

        private void pnlMsg_Gradient(object sender, PaintEventArgs e)
        {
            LinearGradientBrush br = new LinearGradientBrush(this.ClientRectangle,
                                                             color1,
                                                             color2,
                                                             0,
                                                             false);
            //br.RotateTransform(90);
            e.Graphics.FillRectangle(br, this.ClientRectangle);
        }

        private void pnlMsg2_Gradient(object sender, PaintEventArgs e)
        {
            LinearGradientBrush br = new LinearGradientBrush(this.ClientRectangle,
                                                             color2,
                                                             color1,
                                                             0,
                                                             false);
            //br.RotateTransform(90);
            e.Graphics.FillRectangle(br, this.ClientRectangle);
        }
        //---------------------------------------------
		// 선언부
		//---------------------------------------------
		public Thread g_thrListenThreadObj;    // 리슨쓰레드 객체
		public Thread[] g_thrLogThreadObj = new Thread[2];   // WriteLog 쓰레드 객체

		//---------------------------------------------
		// 타이틀 표시 정보
		//---------------------------------------------
		private const string TITLE_BASE     = "WCS_TASK_HOST";                            // @.기본 타이틀
		private const string TITLE_DB_TABLE = "JOB_MST, LUGG_MST, CV_DATA, SC_DATA";       // @.주 사용 테이블
		private cTitleBar m_TitleBar;                                                      // @.타이틀 표시/스크롤 제어

		/*
		 * PsSetMainTitle
		 *   WCS_TASK_HOST [DB(DB종류) : DB명@계정/IP:PORT] [DB TABLE : 테이블명] [COMM0(SRV) => IP : PORT] [COMM1(CLI) => IP : PORT]
		 *   (HOST 는 PLC 종류를 표시하지 않는다. COMM0 은 대기(Listen), COMM1 은 상대(ECS) 접속정보)
		 *   표시내용이 현재 창 폭보다 길면 왼쪽으로 흘러간다.
		 */
		private void PsSetMainTitle()
		{
			string strTitle = TITLE_BASE;

			strTitle += " " + cTitleBar.GfDbInfo();
			strTitle += " [DB TABLE : " + TITLE_DB_TABLE + "]";
			strTitle += " [COMM0(SRV) => 0.0.0.0 : " + modDefApp.g_iListenPort.ToString() + "]";
			strTitle += " [COMM1(CLI) => " + modDefApp.g_strRemoteIP + " : " + modDefApp.g_iRemotePort.ToString() + "]";

			if (m_TitleBar == null) m_TitleBar = new cTitleBar(this);

			m_TitleBar.SetTitle(PutBuildStamp(strTitle));   // 빌드 시각 포함 (2026-11-09)
		}

		//---------------------------------------------
		// 메인화면 로딩 및 초기화
		//---------------------------------------------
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

		private void frmMain_Load(object sender, EventArgs e)
		{
            // @.INI 열기 버튼 (맨 처음 참조하는 INI 를 메모장으로 연다)
            cIniOpener.Attach(this, modDefApp.MAIN_INI);

			int i;
			StatusBar1.Panels[0].Text = modUpdate.__UPDATE_DATE__;
			modDefApp.g_blIsAppExit = false;
			modDefApp.g_strPcNm = SystemInformation.ComputerName;

			if (modCmLib.PrevInstance())
			{
				MessageBox.Show("이미 프로그램이 실행 중입니다.", this.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
				System.Environment.Exit(0);
				return;
			}

			modDefApp.g_frmForm = this;

			modDefApp.g_strUserID = "TSK_HostCom";
			modDefApp.g_strUserName = "Host통신[G-자동창고]";

			if (Pgm_Start() == false)
			{
				System.Environment.Exit(0);
				return;
			}

			PsSetMainTitle();   // @.타이틀에 시스템 구성정보 표시
			PsTaskEvent("START");

			//---------------------------------------------------------------------------------
			// 컨트롤의 System.Windows.Forms.Control.Handle 속성에 액세스하는 잘못된 스레드에 대한 
			// 호출을 catch하는지 여부를 나타내는 값을 가져오거나 설정
			//---------------------------------------------------------------------------------
			CheckForIllegalCrossThreadCalls = false;

            // Log 쓰레드 시작
            // Server WMS, Client ECS 두개의 Log 쓰레드 생성
            for (i = 0; i <= 1; i++)
			{
				modDefApp.g_arrlstLogList[i] = new ArrayList();

				modDefApp.g_areLogExitEvent[i] = new AutoResetEvent(false);
				g_thrLogThreadObj[i] = new Thread(modWorkThread.LogThread);
				g_thrLogThreadObj[i].Name = i.ToString().PadRight(3) + "Log Thread";
				g_thrLogThreadObj[i].Start();
			}

			modDefApp.g_blListenThread = true;
			modDefApp.g_blSrvThread = false;

			tmrMain.Enabled = true;


            #region 공파레트 출고 작업인지에 대한 체크 변수 초기화 
            for (i = 0; i < 10000; i++)
            {
                modDefApp.g_bEmtpyPltJob[i] = false;
            }
            #endregion
        }


		private void tmrMain_Tick(System.Object sender, System.EventArgs e)
		{

            this.Cursor = Cursors.WaitCursor;
			tmrMain.Enabled = false;

            // 리슨 쓰레드 시작
            // Server 시작 
            g_thrListenThreadObj = new Thread(modWorkThread.ListenThread);
            g_thrListenThreadObj.Name = "Socket Listen";
            g_thrListenThreadObj.Start();

            Thread.Sleep(5000);
            // Client 쓰레드 시작
            modDefApp.g_CliWork.m_thrThreadObj = new Thread(modWorkThread.CliWorkThread);
			modDefApp.g_CliWork.m_thrThreadObj.Name = "Client Thread";
			modDefApp.g_CliWork.m_thrThreadObj.Start();

			this.Cursor = Cursors.Default;

			modDefApp.g_blSTOP_REQ = false;

			tmrSTOP_REQ.Enabled = true;

		}

		private void tmrSTOP_REQ_Tick(System.Object sender, System.EventArgs e)
		{
			tmrSTOP_REQ.Enabled = false;

			//### 클라이언트 작업
			// DB LOG IN
			if (modDefApp.g_blSTOP_REQ)
			{
				modCmWork.ShowMsgClient("종료 요구가 설정 되었습니다. ", modDefApp.MSG_IMP);
				this.Close();
			}
			else
			{
				tmrSTOP_REQ.Enabled = true;
			}
		}
		//---------------------------------------------
		// 컨트롤 이벤트
		//---------------------------------------------
        // @.TASK start/stop record : LOG\<TASK>_MMdd.log + EVENT_LOG (MC_TYP=TASK, CMD_STA=START/STOP). Best effort, failures are ignored.
        private void PsTaskEvent(string strEvt)
        {
            string strTask = "HOST";
            string strWh = "";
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
            string strSql = "INSERT INTO EVENT_LOG (WH_TYP, ISSUE_DATE, EVENT_SEQ, MC_TYP, MC_NO, CMD_STA, INS_DT, INS_USER_ID, REMARKS) VALUES ('SYS', CURRENT_DATE, '" + strSeq + "', 'TASK', '" + strTask + "', '" + strEvt + "', CURRENT_DATE, 'TSK_HostCom', '" + strRmk + "')";
#if POSTGRESSQL
            try
            {
                // own short connection (same login info as modCmLib.DBLogIn); the shared m_BDb has no connection bound at this point
                modCmLib.ReadInitProfile();
                string strConn = "host=" + modDefApp.g_User.g_strDbIP + ";username=" + modDefApp.g_User.g_strUserID + ";password=" + modDefApp.g_User.g_strUserPassword + ";database=" + modDefApp.g_User.g_strDatabase + ";Timeout=3;";
                using (Npgsql.NpgsqlConnection cn = new Npgsql.NpgsqlConnection(strConn))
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

		private void frmMain_FormClosing(object sender, FormClosingEventArgs e)
		{
			string strSql = null;
			int iCnt = 0;

			if (modDefApp.g_blSTOP_REQ == false)
			{
				if (MessageBox.Show("종료 하시겠습니까? ", this.Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Cancel)
				{
					e.Cancel = true;
					return;
				}
			}

			int i = 0;

			this.Cursor = Cursors.WaitCursor;

			modCmWork.ShowMsgClient("종료 중... 잠시 기다리세요.", modDefApp.MSG_IMP);
			this.Text = "종료 중... 잠시 기다리세요.";
			modDefApp.g_blIsAppExit = true;

			if (modDefApp.g_blSrvThread == false)
			{
				modDefApp.g_blListenThread = false;
			}
			else
			{
				modDefApp.g_blSrvThread = false;

				//서버 쓰레드 종료
				if ((modDefApp.g_SrvWork.m_thrThreadObj != null))
				{
					modCmWork.CloseSocket(ref modDefApp.g_SrvWork.m_sktSock);
					modDefApp.g_SrvWork.m_thrThreadObj.Join();
				}
			}

			//클라이언트 쓰레드 종료
			if ((modDefApp.g_CliWork.m_thrThreadObj != null))
			{
				modDefApp.g_CliWork.m_areCliExitEvent.Set();
				modDefApp.g_CliWork.m_thrThreadObj.Join();
			}

            //modDefApp.g_CliWork.m_BDb.BeginTrans();
            //modDefApp.g_CliWork.m_BDb.ParamsClear();

            //strSql = modDefApp.CRLF + "  UPDATE SVR_PRS_INF ";
            //strSql += modDefApp.CRLF + "    SET RUN_CPT_NM   = '' ";
            //strSql += modDefApp.CRLF + "      , RUN_CPT_IP   = '' ";
            //strSql += modDefApp.CRLF + "      , STOP_DT      =  " + modDateTime.SYSDATE;
            //strSql += modDefApp.CRLF + "      , STOP_REQ_YON =  " + modDefApp.g_CliWork.m_BDb.ParamsAdd("N");
            //strSql += modDefApp.CRLF + "  WHERE SYS_GRP       =  " + modDefApp.g_CliWork.m_BDb.ParamsAdd("SYS_GRP", modDefApp.SYS_GRP);
            //strSql += modDefApp.CRLF + "    AND PRS_ID       =  " + modDefApp.g_CliWork.m_BDb.ParamsAdd("PRS_ID", modDefApp.PRS_ID);

            //iCnt = modDefApp.g_CliWork.m_BDb.ExcuteNonQry_Par(ref strSql);

            //if (iCnt != 1)
            //{
            //    modDefApp.g_CliWork.m_BDb.trnMain.Rollback();
            //    MessageBox.Show("TABLE[SVR_PRS_INF] Update 실패.", this.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            //}
            //else
            //{
            //    modDefApp.g_CliWork.m_BDb.trnMain.Commit();
            //}

			PsTaskEvent("STOP");
			if ((modDefApp.g_CliWork.m_BDb.conMain != null))
			{
				modDefApp.g_CliWork.m_BDb.conMain.Close();
			}

			this.Cursor = Cursors.Default;

		}

		private void btnExit_Click(object sender, EventArgs e)
		{
			this.Close();
		}

		private void btnDelLogClient_Click(object sender, EventArgs e)
		{
			lsvMsgClient.Items.Clear();
		}

		private void btnDelLogServer_Click(object sender, EventArgs e)
		{
			lsvMsgServer.Items.Clear();
		}

		private void lsvMsgClient_Click(object sender, EventArgs e)
		{

			try
			{
				if (lsvMsgClient.SelectedItems.Count > 0)
				{
					txtDetail.Text = lsvMsgClient.SelectedItems[0].SubItems[3].Text;
				}
			}
			catch (Exception ex)
			{
			}

		}

		private void lsvMsgServer_Click(object sender, EventArgs e)
		{

			try
			{
				if (lsvMsgServer.SelectedItems.Count > 0)
				{
					txtDetail2.Text = lsvMsgServer.SelectedItems[0].SubItems[3].Text;
				}
			}
			catch (Exception ex)
			{
			}

		}

		//---------------------------------------------
		// 함수
		//---------------------------------------------
		public void LogThreadEnd()
		{
			int i = 0;

			for (i = 0; i <= 1; i++)
			{
				modDefApp.g_areLogExitEvent[i].Set();
				g_thrLogThreadObj[i].Join();
			}
		}
        //---------------------------------------------
        // 함수
        //---------------------------------------------
        // 작업생성         - 트랜젝션 없음
        /*
         * GsPairLuggNo :: 짝 작업번호를 JOB_MST 에 넣을 모양으로 다듬는다.
         *
         *   전문에서는 네 자리 숫자로 오고, 짝이 없으면 0 이나 공백이다.
         *   앞에 붙은 0 을 떼어 JOB_MST.LUGG_NO 와 같은 모양으로 맞춘다.
         *   (LUGG_NO 는 varchar(4) 에 '1092' 처럼 들어간다)
         *   짝이 없으면 '0' 으로 둔다. NULL 로 두면 조회에서 가려내기 번거롭다.
         */
        // @.창고가 비어 오면 예전처럼 이 태스크의 기본 창고로 간다.
        public static string GsWhTypOrDefault(string strWhTyp)
        {
            if (string.IsNullOrEmpty(strWhTyp)) return modDefApp.WH_TYP;

            string strTrim = strWhTyp.Trim();
            if (strTrim.Length == 0) return modDefApp.WH_TYP;

            return strTrim;
        }

        public static string GsPairLuggNo(string strPairLuggNo)
        {
            if (string.IsNullOrEmpty(strPairLuggNo)) return "0";

            string strTrim = strPairLuggNo.Trim();
            if (strTrim.Length == 0) return "0";

            int nPair = 0;
            if (!int.TryParse(strTrim, out nPair)) return "0";
            if (nPair <= 0) return "0";

            return nPair.ToString();
        }

        public bool InsertJobMst(CUserDb bDb 
                                , string strLuggNo
                                , string strStartPos
                                , string strStartLoc
                                , string strDestPos
                                , string strDestLoc
                                , string strJob_Define
                                , string strLotNo = ""
                                , string strPriority = "000"
                                , string strSize = "0"
                                  , bool bServerSocket = false
                                // @.짝 작업번호. 트윈 포크 크레인이 한 번에 두 개를 집는 짝이다.
                                //   지시 전문(문서 IV.1) +55(4) Pair Luggage No. 에서 온다.
                                //   짝이 없으면 "0" 이다.
                                , string strPairLuggNo = "0"
                                /*
                                 * @.이 작업이 속한 창고. 지시 전문의 창고구분에서 온다.
                                 *     A : PalletRack -> 10      B : P-BoxRack -> 20
                                 *
                                 *   전에는 늘 modDefApp.WH_TYP(10) 을 박아 넣었다. 그래서 P-BOX
                                 *   작업도 WH_TYP 10 으로 들어갔고, 완료보고의 창고구분이 늘 'A'
                                 *   로 나가 상위가 못 알아봤다. CSrvWork 는 창고구분을 읽어
                                 *   두고도 주석 처리된 INSERT 쪽에서만 쓰고 있었다.
                                 *
                                 *   비워 두면 예전처럼 modDefApp.WH_TYP 로 간다.
                                 */
                                , string strWhTyp = null
                                , String strUserData = ""
                                , string strLdCtnNo = ""
                                , string strProductId = "")
        {
            string strTitle = "[InsertJobMst] .. ";
            string strSql = "";
            string strLog = "";
            #region 작업 생성
            //bDb.BeginTrans();

            //bDb.ParamsClear();

            strSql = "INSERT INTO JOB_MST                       ";
            strSql += modDefApp.CRLF + "(  WH_TYP			    ";
            strSql += modDefApp.CRLF + " , LUGG_NO			    ";
            strSql += modDefApp.CRLF + " , START_POS			";
            strSql += modDefApp.CRLF + " , START_LOCATION    	";
            strSql += modDefApp.CRLF + " , DEST_POS          	";
            strSql += modDefApp.CRLF + " , DEST_LOCATION     	";
            strSql += modDefApp.CRLF + " , JOB_TYP		        ";
            strSql += modDefApp.CRLF + " , JOB_STATUS        	";
            strSql += modDefApp.CRLF + " , LOT_NO		    	";
            strSql += modDefApp.CRLF + " , JOB_PRIORITY     	";
            strSql += modDefApp.CRLF + " , PRODUCT_SIZE     	";
            strSql += modDefApp.CRLF + " , INS_DT		    	";
            strSql += modDefApp.CRLF + " , INS_USER_ID       	";
            strSql += modDefApp.CRLF + " , REMARKS          	";
            strSql += modDefApp.CRLF + " , PAIR_LUGG_NO      	";
            strSql += modDefApp.CRLF + " , BCR_BOTTOM      	    ";
            strSql += modDefApp.CRLF + " , ITEM_INFO      	    ";
            strSql += modDefApp.CRLF + " , ITEM_INFO2           ";
            strSql += modDefApp.CRLF + " , WC_STEP )         	";
            strSql += modDefApp.CRLF + "VALUES ('" + GsWhTypOrDefault(strWhTyp) + "'";
            strSql += modDefApp.CRLF + "     ,  '" + strLuggNo + "'";
            strSql += modDefApp.CRLF + "     ,  '" + strStartPos + "'";
            strSql += modDefApp.CRLF + "     ,  '" + strStartLoc + "'";
            strSql += modDefApp.CRLF + "     ,  '" + strDestPos + "'";
            strSql += modDefApp.CRLF + "     ,  '" + strDestLoc + "'";
            strSql += modDefApp.CRLF + "     ,  '" + strJob_Define + "'";
            strSql += modDefApp.CRLF + "     ,  '99'";
            strSql += modDefApp.CRLF + "     ,  '" + strLotNo + "'";
            strSql += modDefApp.CRLF + "     ,  '" + strPriority + "'";
            strSql += modDefApp.CRLF + "     ,  '" + strSize + "'";
            strSql += modDefApp.CRLF + "     ,   " + modDateTime.SYSDATE;
            strSql += modDefApp.CRLF + "     ,  'HOST_TASK'";
            strSql += modDefApp.CRLF + "     ,  ''";
            strSql += modDefApp.CRLF + "     ,  '" + GsPairLuggNo(strPairLuggNo) + "'";
            strSql += modDefApp.CRLF + "     ,  '" + strLdCtnNo + "'";
            strSql += modDefApp.CRLF + "     ,  '" + strProductId + "'";
            strSql += modDefApp.CRLF + "     ,  '" + strUserData + "'";
            strSql += modDefApp.CRLF + "     ,  '0');";

            int iSelCnt = bDb.ExcuteNonQry_Par(ref strSql);

            if (iSelCnt <= 0)
            {
                // @.0(한 건도 안 들어감) 과 음수(DB 에러) 를 가려 적는다.
                //   예전에는 둘 다 [DB Err:] 가 비어 나와 까닭을 알 수 없었다.
                string strWhy = (iSelCnt < 0)
                    ? (string.IsNullOrEmpty(bDb.strErrMsg) ? "(에러 메시지가 비어 있다)" : bDb.strErrMsg)
                    : "DB 에러는 없는데 한 건도 들어가지 않았다";

                strLog = string.Format("작업 생성에 실패하였습니다. [작업번호:{0}][출발지:{1}][출발LOC:{2}][도착지:{3}][도착LOC:{4}][LOT_NO:{5}][SIZE:{6}][까닭:{7}]",
                    strLuggNo, strStartPos, strStartLoc, strDestPos, strDestLoc, strLotNo, strSize, strWhy);
                if (bServerSocket == true)
                {
                    modCmWork.ShowMsgServer(strTitle + strLog, modDefApp.MSG_ERR);
                }
                else
                {
                    modCmWork.ShowMsgClient(strTitle + strLog, modDefApp.MSG_ERR);
                }
                return false;
            }
            #endregion
            return true;
        }
        /*
         * GfMakeIfLogMsg
         *   소켓 전문을 HOST_IF_LOG.MESSAGE 에 넣을 수 있는 형태로 정리한다.
         *   - NUL(0x00) 뒤는 버퍼 여백이므로 잘라낸다.
         *     (PostgreSQL 은 텍스트에 NUL 을 허용하지 않아 INSERT 자체가 실패한다)
         *   - STX/ETX 는 전문 경계라 눈에 보이게 <STX> <ETX> 로 바꾼다.
         *   - 그 외 제어문자는 점으로 바꾼다.
         */
        public static string GfMakeIfLogMsg(string strMsg)
        {
            if (string.IsNullOrEmpty(strMsg)) return "";

            int nNul = strMsg.IndexOf('\0');
            if (nNul >= 0) strMsg = strMsg.Substring(0, nNul);

            System.Text.StringBuilder sb = new System.Text.StringBuilder(strMsg.Length + 16);
            foreach (char c in strMsg)
            {
                if (c == (char)0x02) sb.Append("<STX>");
                else if (c == (char)0x03) sb.Append("<ETX>");
                else if (c < 0x20 || c == 0x7F) sb.Append('.');
                else sb.Append(c);
            }
            return sb.ToString().TrimEnd();
        }


        //---------------------------------------------
        // 함수
        //---------------------------------------------
        // 인터페이스 기록 입력 
        public bool InsertHostIfLog(CUserDb bDb, string strMsg, string strHostCmd, string strDirection, bool bServerSocket = false)
        {
            // @.설비 상태전문(S)은 1초에 수십 건이라 HOST_IF_LOG 의 99% 를 차지했다(시간당 약 21만 건, 3,800만 건 / 4.9GB).
            //   조회할 일이 없어 기록하지 않는다. 작업지시(O)/완료보고(F)/그 밖의 전문은 그대로 남긴다.
            if (strHostCmd == "S")
                return true;

            string strTitle = "[InsertHostIfLog] .. ";
            #region HOST_IF_LOG에 기록하기
            //if (strHostCmd != "S")
            //{
                bDb.BeginTrans();

                bDb.ParamsClear();
            //}
            string strSql = "";
            string strLog = "";
            //string strMsg = System.Text.Encoding.Default.GetString(m_bytTxBuff);
            string strSql1 = "";
            string strSql2 = "";

            // @.전문을 그대로 이어붙이면 안 된다.
            //   전문에 작은따옴표가 하나만 있어도 SQL 이 깨지고,
            //   NUL(0x00) 이 섞이면 PostgreSQL 이 통째로 거부한다.
            //   그래서 읽을 수 있게 정리한 뒤 파라미터로 바인딩한다.
            string strSafeMsg = GfMakeIfLogMsg(strMsg);

            strSql = "INSERT INTO HOST_IF_LOG       ";
            strSql += modDefApp.CRLF + "(  WH_TYP	";
            strSql += modDefApp.CRLF + " , LOG_DATE	";
            strSql += modDefApp.CRLF + " , LOG_TIME	";
            strSql += modDefApp.CRLF + " , HOST_CMD ";
            strSql += modDefApp.CRLF + " , DIRECTION";
            strSql += modDefApp.CRLF + " , MESSAGE  ";
            strSql += modDefApp.CRLF + " , LUGG_NO	";
            strSql += modDefApp.CRLF + " , BCR_BOTTOM";
            strSql += modDefApp.CRLF + " , BCR_TOP	";
            strSql += modDefApp.CRLF + " , INS_DT   ";
            strSql += modDefApp.CRLF + " , INS_USER_ID)";
            strSql += modDefApp.CRLF + "VALUES (";
            strSql += modDefApp.CRLF + "  " + bDb.ParamsAdd("WH_TYP", modDefApp.WH_TYP);
            strSql += modDefApp.CRLF + ",  " + modDateTime.SYSDATE_TO_CDT;
            strSql += modDefApp.CRLF + ",  " + modDateTime.SYSDATE_TO_CTM;
            strSql += modDefApp.CRLF + ", " + bDb.ParamsAdd("HOST_CMD", strHostCmd);
            strSql += modDefApp.CRLF + ", " + bDb.ParamsAdd("DIRECTION", strDirection);
            strSql += modDefApp.CRLF + ", " + bDb.ParamsAdd("MESSAGE", strSafeMsg);
            strSql += modDefApp.CRLF + ", ''";               // 작업번호 사용안함!
            strSql += modDefApp.CRLF + ", ''";               // 바코드 하단 사용안함
            strSql += modDefApp.CRLF + ", ''";               // 바코드 상단 사용안함
            strSql += modDefApp.CRLF + ", " + modDateTime.SYSDATE;
            strSql += modDefApp.CRLF + ", 'HOST_TASK')";

            //strSql = strSql1 + strSql2;
            int iSelCnt = bDb.ExcuteNonQry_Par(ref strSql);

            if (iSelCnt <= 0)
            {
                string strTemp = "";
                if (iSelCnt < 0)
                {
                    strTemp = string.Format("[DB Error : {0}", bDb.ErrMsg);
                }
                else //if (iSelCnt == 0)
                {
                    strTemp = string.Format("[HOST_CMD:{0}][MSG:{1}]", strHostCmd, GfMakeIfLogMsg(strMsg));
                }

                strLog = string.Format("HOST 인터페이스 정보 입력에 실패하였습니다. {0}", strTemp);
                if (bServerSocket == true)
                {
                    modCmWork.ShowMsgServer(strTitle + strLog, modDefApp.MSG_ERR);
                }
                else
                {
                    modCmWork.ShowMsgClient(strTitle + strLog, modDefApp.MSG_ERR);
                }

                bDb.RollbackTrans();
                return false;
            }

            bDb.CommitTrans();
            return true;

            #endregion
        }
        #region 공파레트 입출고 관련 작업정보 UPDATE 하는 함수
        public bool UpdateHostEmptyPlt(CUserDb bDb, string strEmtpyPltKind, string strEmtpyPltStation, string strLuggNo, string strWhereStatus = "", string strSetStatus = "")
        {
            string strTitle = "[UpdateHostEmptyPlt] .. ";

            if (strLuggNo == "0" || strLuggNo == "")
            {
                modDefApp.GM_RTN_MSG = strTitle + string.Format(
                    "작업번호가 없어 공파레트 정보를 고치지 못했습니다. [종류:{0}][작업대:{1}][작업번호:{2}]",
                    strEmtpyPltKind, strEmtpyPltStation, strLuggNo);
                modCmWork.ShowMsgServer(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                return false;
            }
            bDb.BeginTrans();

            bDb.ParamsClear();

            string strSql = "UPDATE HOST_EMPTY_PLT ";
            strSql += modDefApp.CRLF + "    SET LUGG_NO = " + bDb.ParamsAdd("SET_LUGG_NO", strLuggNo);
            if (strSetStatus != "")
                strSql += modDefApp.CRLF + "    , STATUS  = " + bDb.ParamsAdd("SET_STATUS", strSetStatus);

            strSql += modDefApp.CRLF + "      , UPD_ID  = 'HOST_TASK'";
            strSql += modDefApp.CRLF + "      , UPD_DT  = " + modDateTime.SYSDATE;
            // @.P-BOX 작업대(WH_TYP 20)도 같이 본다. 공파레트 자리는 창고를 가리지 않는다.
            strSql += modDefApp.CRLF + "  WHERE WH_TYP  IN " + modDefApp.GsWhTypList();
            strSql += modDefApp.CRLF + "    AND STATUS  = " + bDb.ParamsAdd("WHERE_STATUS", strWhereStatus);

            if (strWhereStatus != "" && strSetStatus != "")
            {
                strSql += modDefApp.CRLF + "    AND LUGG_NO = " + bDb.ParamsAdd("WHERE_LUGG_NO", strLuggNo);
            }
            else
            {
                strSql += modDefApp.CRLF + "    AND KIND    = " + bDb.ParamsAdd("KIND", strEmtpyPltKind);
                strSql += modDefApp.CRLF + "    AND STN     = " + bDb.ParamsAdd("STN", strEmtpyPltStation);
                strSql += modDefApp.CRLF + "    AND LUGG_NO = '0'";
            }

            int iSelCnt = bDb.ExcuteNonQry_Par(ref strSql);

            /*
             * 여기서 조용히 빠지면 공파레트가 왜 안 움직이는지 찾을 길이 없었다.
             * 0 과 음수는 다른 일이므로 갈라서 남긴다.
             *   음수 : DATABASE 에러. ErrMsg 가 까닭을 들고 있다.
             *   0    : 에러는 없고, 고칠 줄을 못 찾은 것이다. HOST_EMPTY_PLT 에
             *          그 종류·작업대 줄이 없거나, 이미 다른 작업번호가 올라가
             *          있어 LUGG_NO = '0' 조건에 걸리지 않는 때다.
             * 아래 두 번째 if (iSelCnt == 0) 는 앞의 <= 0 에 먹혀 한 번도 돌지
             * 않던 죽은 가지였다. 지웠다.
             */
            if (iSelCnt < 0)
            {
                string strErr = bDb.ErrMsg;
                if (string.IsNullOrEmpty(strErr)) strErr = "(에러 메시지가 비어 있다)";

                modDefApp.GM_RTN_MSG = strTitle + "HOST_EMPTY_PLT UPDATE중 DATABASE 에러., MESSAGE [" + strErr
                                     + "] [종류:" + strEmtpyPltKind + "][작업대:" + strEmtpyPltStation
                                     + "][작업번호:" + strLuggNo + "]" + modDefApp.CRLF + strSql;
                modCmWork.ShowMsgServer(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);

                bDb.RollbackTrans();
                return false;
            }

            if (iSelCnt == 0)
            {
                modDefApp.GM_RTN_MSG = strTitle + string.Format(
                    "고칠 공파레트 줄을 찾지 못했습니다. [종류:{0}][작업대:{1}][작업번호:{2}][창고:{3}]{4}",
                    strEmtpyPltKind, strEmtpyPltStation, strLuggNo, modDefApp.GsWhTypList(),
                    (strWhereStatus != "" && strSetStatus != "")
                        ? "[상태조건:" + strWhereStatus + "->" + strSetStatus + "]"
                        : "[상태조건:" + strWhereStatus + "][LUGG_NO='0' 인 줄만]");
                modCmWork.ShowMsgServer(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);

                bDb.RollbackTrans();
                return false;
            }

            if (iSelCnt > 0)
            {
                int nLuggNo = Convert.ToInt32(strLuggNo);
                // 변수 지우기
                if (strWhereStatus != "" && strSetStatus != "")
                {
                    modDefApp.g_bEmtpyPltJob[nLuggNo] = false;
                }
                else
                {
                    modDefApp.g_strEmtpyPltKind = "";
                    modDefApp.g_strEmtpyPltStation = "";
                    modDefApp.g_bEmtpyPltJob[nLuggNo] = true;
                }
            }
            bDb.CommitTrans();
            return true;
        }
        #endregion        // 작업삭제 
        public bool DeleteJobMst(CUserDb bDb, bool bTrans, string strLuggNo, bool bJobComplete = false, bool bServerSocket = false)
        {
            string strTitle = "[DeleteJobMst] .. ";
            string strSql;

            try
            {
                bDb.ParamsClear();

                strSql = "";
                strSql += modDefApp.CRLF + " SELECT *               ";
                strSql += modDefApp.CRLF + "   FROM JOB_MST         ";
                strSql += modDefApp.CRLF + "  WHERE WH_TYP        IN " + modDefApp.GsWhTypList();
                strSql += modDefApp.CRLF + "    AND LUGG_NO       = " + bDb.ParamsAdd("LUGG_NO", strLuggNo);

                if (bJobComplete == true)
                {
                    strSql += modDefApp.CRLF + "    AND JOB_STATUS    IN ('19', '29')";
                }
                int nRtn = bDb.ExcuteQry_Par(ref strSql);
                /*
                 * 0 과 음수는 다른 일이다.
                 *
                 *   ExcuteQry_Par 는 성공하면 가져온 행수를, 실패하면 음수를
                 *   돌려주고 ErrMsg 를 채운다. 0 은 "에러 없이 한 건도 없음" 이라
                 *   ErrMsg 가 비어 있다.
                 *
                 *   예전에는 둘을 nRtn <= 0 으로 묶어 두 경우 모두
                 *   "DATABASE 에러., MESSAGE []" 로 찍었다. 메시지가 비어 있으니
                 *   무엇이 잘못됐는지 알 길이 없었다.
                 *
                 *   찾지 못한 것이면 무엇으로 찾았는지를 적어 준다.
                 */
                if (nRtn == 0)
                {
                    modDefApp.GM_RTN_MSG = strTitle + string.Format(
                        "지울 작업을 찾지 못했습니다. [작업번호:{0}][창고:{1}]{2}",
                        strLuggNo, modDefApp.GsWhTypList(),
                        bJobComplete ? "[상태조건:19 또는 29]" : "");

                    if (bServerSocket == true)
                        modCmWork.ShowMsgServer(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                    else
                        modCmWork.ShowMsgClient(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);

                    return false;
                }

                if (nRtn < 0)
                {
                    string strErr = bDb.ErrMsg;
                    if (string.IsNullOrEmpty(strErr)) strErr = "(에러 메시지가 비어 있다)";

                    modDefApp.GM_RTN_MSG = strTitle + "JOB_MST SELECT중 DATABASE 에러., MESSAGE [" + strErr
                                         + "] [작업번호:" + strLuggNo + "]" + modDefApp.CRLF + strSql;
                    if (bServerSocket == true)
                    {
                        modCmWork.ShowMsgServer(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                    }
                    else
                    {
                        modCmWork.ShowMsgClient(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                    }
                    return false;
                }


                if (bTrans == true)
                    bDb.BeginTrans();
                bDb.ParamsClear();

                // 삭제 전 작업정보이력생성.
                strSql = "";
                strSql += modDefApp.CRLF + " INSERT INTO JOB_MST_HIS                                                           ";
                strSql += modDefApp.CRLF + "           ( INS_DATE                                                              ";
                strSql += modDefApp.CRLF + "           , INS_TIME                                                              ";
                strSql += modDefApp.CRLF + "           , WH_TYP                                                                ";
                strSql += modDefApp.CRLF + "           , LUGG_NO                                                               ";
                strSql += modDefApp.CRLF + "           , START_POS                                                             ";
                strSql += modDefApp.CRLF + "           , START_LOCATION                                                        ";
                strSql += modDefApp.CRLF + "           , DEST_POS                                                              ";
                strSql += modDefApp.CRLF + "           , DEST_LOCATION                                                         ";
                strSql += modDefApp.CRLF + "           , TURN                                                                  ";
                strSql += modDefApp.CRLF + "           , PRODUCT_ID                                                            ";
                strSql += modDefApp.CRLF + "           , PRODUCT_SIZE                                                          ";
                strSql += modDefApp.CRLF + "           , JOB_TYP                                                               ";
                strSql += modDefApp.CRLF + "           , BCR_TOP                                                               ";
                strSql += modDefApp.CRLF + "           , BCR_BOTTOM                                                            ";
                strSql += modDefApp.CRLF + "           , MES_WRITE_YN                                                          ";
                strSql += modDefApp.CRLF + "           , CMD_STA                                                               ";
                strSql += modDefApp.CRLF + "           , JOB_KIND                                                              ";
                strSql += modDefApp.CRLF + "           , JOB_STATUS                                                            ";
                strSql += modDefApp.CRLF + "           , JOB_PRIORITY                                                          ";
                strSql += modDefApp.CRLF + "           , MES_ERROR_CD                                                          ";
                strSql += modDefApp.CRLF + "           , OD_LAST_PAGE                                                          ";
                strSql += modDefApp.CRLF + "           , OD_LAST_USER                                                          ";
                strSql += modDefApp.CRLF + "           , JOB_START_DT                                                          ";
                strSql += modDefApp.CRLF + "           , INS_DT                                                                ";
                strSql += modDefApp.CRLF + "           , INS_USER_ID                                                           ";
                strSql += modDefApp.CRLF + "           , REMARKS                                                               ";
                strSql += modDefApp.CRLF + "           , TRAY_TYP                                                              ";
                strSql += modDefApp.CRLF + "           , TRAY_LEV                                                              ";
                strSql += modDefApp.CRLF + "           , HS_TRACK_NO                                                           ";
                strSql += modDefApp.CRLF + "           , SC_NO                                                                 ";
                strSql += modDefApp.CRLF + "           , DURATION_TIME                                                         ";
                strSql += modDefApp.CRLF + "           , SYSTEM_BYTE                                                           ";
                strSql += modDefApp.CRLF + "           , S6F12_RESPONSE                                                        ";
                strSql += modDefApp.CRLF + "           , S6F11_YON                                                             ";
                strSql += modDefApp.CRLF + "           , CEID_NAME                                                             ";
                strSql += modDefApp.CRLF + "           , FK_NO                                                                 ";
                strSql += modDefApp.CRLF + "           , AGING_TIME                                                            ";
                strSql += modDefApp.CRLF + "           , PAIR_LUGG_NO                                                          ";
                strSql += modDefApp.CRLF + "           , LOT_NO                                                                ";
                strSql += modDefApp.CRLF + "           , ITEM_INFO                                                             ";
                strSql += modDefApp.CRLF + "           , ITEM_INFO2 )                                                          ";
                strSql += modDefApp.CRLF + " SELECT " + modDateTime.SYSDATE_TO_CDT + " AS INS_DATE                             ";
                strSql += modDefApp.CRLF + "      , " + modDateTime.SYSDATE_TO_CTM + " AS INS_TIME, WH_TYP, LUGG_NO, START_POS ";
                strSql += modDefApp.CRLF + "      , START_LOCATION, DEST_POS, DEST_LOCATION, TURN, PRODUCT_ID, PRODUCT_SIZE    ";
                strSql += modDefApp.CRLF + "      , JOB_TYP, BCR_TOP, BCR_BOTTOM, MES_WRITE_YN, CMD_STA, JOB_KIND, JOB_STATUS  ";
                strSql += modDefApp.CRLF + "      , JOB_PRIORITY, MES_ERROR_CD, OD_LAST_PAGE, OD_LAST_USER , COALESCE(JOB_START_DT, INS_DT)      ";   // @.이력의 JOB_START_DT 에 작업 등록 시각(JOB_MST.INS_DT)을 남긴다. IO TASK 의 이력 기록과 같다. (2026-11-27)
                strSql += modDefApp.CRLF + "      , " + modDateTime.SYSDATE + " AS INS_DT, 'HOST_TASK', REMARKS, TRAY_TYP      ";
                strSql += modDefApp.CRLF + "      , TRAY_LEV, HS_TRACK_NO, SC_NO, DURATION_TIME, SYSTEM_BYTE, S6F12_RESPONSE   ";
                strSql += modDefApp.CRLF + "      , S6F11_YON, CEID_NAME, FK_NO, AGING_TIME, PAIR_LUGG_NO, LOT_NO              ";
                strSql += modDefApp.CRLF + "      , ITEM_INFO, ITEM_INFO2                                                      ";
                strSql += modDefApp.CRLF + "   FROM JOB_MST                                                                    ";
                strSql += modDefApp.CRLF + "  WHERE WH_TYP        IN " + modDefApp.GsWhTypList();
                strSql += modDefApp.CRLF + "    AND LUGG_NO       = " + bDb.ParamsAdd("LUGG_NO", strLuggNo);

                nRtn = bDb.ExcuteNonQry_Par(ref strSql);
                if (nRtn < 0)
                {
                    modDefApp.GM_RTN_MSG = strTitle + "JOB_MST_HIS INSERT중 DATABASE 에러., MESSAGE [" + bDb.ErrMsg + "]";
                    if (bServerSocket == true)
                    {
                        modCmWork.ShowMsgServer(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                    }
                    else
                    {
                        modCmWork.ShowMsgClient(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                    }

                    if (bTrans == true)
                        bDb.RollbackTrans();

                    return false;
                }

                if (nRtn == 0)
                {
                    modDefApp.GM_RTN_MSG = strTitle + "JOB_MST_HIS INSERT중 DATA가 없습니다.," +
                                "WH_TYP=[" + modDefApp.WH_TYP.ToString() + "]" +
                                "LUGG_NO=[" + strLuggNo + "]";
                    if (bServerSocket == true)
                    {
                        modCmWork.ShowMsgServer(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                    }
                    else
                    {
                        modCmWork.ShowMsgClient(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                    }

                    if (bTrans == true)
                        bDb.RollbackTrans();

                    return false;
                }

                bDb.ParamsClear();
                strSql = "";
                strSql += modDefApp.CRLF + " DELETE                                           ";
                strSql += modDefApp.CRLF + "   FROM JOB_MST                                   ";
                strSql += modDefApp.CRLF + "  WHERE WH_TYP        IN " + modDefApp.GsWhTypList();
                strSql += modDefApp.CRLF + "    AND LUGG_NO       = " + bDb.ParamsAdd("LUGG_NO", strLuggNo);
                if (bJobComplete == true)
                {
                    strSql += modDefApp.CRLF + "    AND JOB_STATUS    IN ('19', '29')";
                }
                nRtn = bDb.ExcuteNonQry_Par(ref strSql);
                if (nRtn < 0)
                {
                    modDefApp.GM_RTN_MSG = strTitle + "JOB_MST DELETE중 DATABASE 에러., MESSAGE [" + bDb.ErrMsg + "]";
                    if (bServerSocket == true)
                    {
                        modCmWork.ShowMsgServer(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                    }
                    else
                    {
                        modCmWork.ShowMsgClient(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                    }

                    if (bTrans == true)
                        bDb.RollbackTrans();

                    return false;
                }

                if (nRtn == 0)
                {
                    modDefApp.GM_RTN_MSG = strTitle + "JOB_MST DELETE중 DATA가 없습니다.," +
                                "WH_TYP=[" + modDefApp.WH_TYP.ToString() + "]" +
                                "LUGG_NO=[" + strLuggNo + "]";
                    if (bServerSocket == true)
                    {
                        modCmWork.ShowMsgServer(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                    }
                    else
                    {
                        modCmWork.ShowMsgClient(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                    }

                    if (bTrans == true)
                        bDb.RollbackTrans();

                    return false;
                }

                modDefApp.GM_RTN_MSG = strTitle + "정상 처리되었습니다. 작업번호[" + strLuggNo + "]";
                if (bServerSocket == true)
                {
                    modCmWork.ShowMsgServer(modDefApp.GM_RTN_MSG, modDefApp.MSG_NOR);
                }
                else
                {
                    modCmWork.ShowMsgClient(modDefApp.GM_RTN_MSG, modDefApp.MSG_NOR);
                }

                if (bTrans == true)
                    bDb.CommitTrans();

            }
            catch (Exception ex)
            {
                if (bTrans == true)
                    bDb.RollbackTrans();

                modDefApp.GM_RTN_MSG = strTitle + "작업중 예외 발생 " + ex.ToString();
                if (bServerSocket == true)
                {
                    modCmWork.ShowMsgServer(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                }
                else
                {
                    modCmWork.ShowMsgClient(modDefApp.GM_RTN_MSG, modDefApp.MSG_ERR);
                }
                return false;
            }
            return true;
        }

		//최초작성자	: BASE(이길문)
		//작성일		: 20160829
		//설명		: 프로그램시작(서버프로그램등록여부 및 실행여부 체크, 서버프로그램정보UPDATE)
		private bool Pgm_Start()
		{
			string strSql = null;
			int iCnt = 0;
			int iFor = 0;
			int iWhCnt = 0;

			if (!modCmLib.DBLogIn(ref modDefApp.g_CliWork.m_BDb.conMain))
			{
				return false;
			}

            return true;

			//--------------------------------------------------
			// IP Get 
			// 네크워크가 연결되지 않은 상태에서 에러 발생
			// DB Login후에 처리함
			//--------------------------------------------------
			modDefApp.g_strPcIp = "";
			foreach (IPAddress MyIPAddress in Dns.GetHostAddresses(Dns.GetHostName()))
			{
				if (!MyIPAddress.IsIPv6LinkLocal)
				{
					if (string.IsNullOrEmpty(modDefApp.g_strPcIp))
					{
						modDefApp.g_strPcIp = MyIPAddress.ToString();
					}
					else
					{
						if (Strings.Len(modDefApp.g_strPcIp) + Strings.Len(MyIPAddress.ToString()) <= 92)
						{
							modDefApp.g_strPcIp += ";" + MyIPAddress.ToString();
						}
					}
				}
			}

			modDefApp.g_CliWork.m_BDb.Init();
			modDefApp.g_CliWork.m_BDb.ParamsClear();

            //strSql = modDefApp.CRLF + "  SELECT * ";
            //strSql += modDefApp.CRLF + "   FROM SVR_PRS_INF ";
            //strSql += modDefApp.CRLF + "  WHERE SYS_GRP =  " + modDefApp.g_CliWork.m_BDb.ParamsAdd("SYS_GRP", modDefApp.SYS_GRP);
            //strSql += modDefApp.CRLF + "    AND PRS_ID =  " + modDefApp.g_CliWork.m_BDb.ParamsAdd("PRS_ID", modDefApp.PRS_ID);

            //iCnt = modDefApp.g_CliWork.m_BDb.ExcuteQry_Par(ref strSql);

            //if (iCnt < 0)
            //{
            //    modDefApp.g_CliWork.m_BDb.conMain.Close();
            //    return false;
            //}
            //if (iCnt == 0)
            //{
            //    modDefApp.g_CliWork.m_BDb.conMain.Close();
            //    MessageBox.Show("서버프로그램으로 등록되어 있지 않습니다." + modDefApp.CRLF + modDefApp.CRLF + "프로그램으로 실행 할 수 없습니다.", this.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            //    return false;
            //}
            //if ("" + modDefApp.g_CliWork.m_BDb.dtMain.Rows[0]["RUN_CHK_TYP"].ToString() != "XX")
            //{
            //    if ("" + modDefApp.g_CliWork.m_BDb.dtMain.Rows[0]["RUN_CHK_TYP"].ToString() != "NM")
            //    {
            //        if (!string.IsNullOrEmpty("" + modDefApp.g_CliWork.m_BDb.dtMain.Rows[0]["RUN_CPT_IP"].ToString()))
            //        {
            //            if ("" + modDefApp.g_CliWork.m_BDb.dtMain.Rows[0]["RUN_CPT_IP"].ToString() != modDefApp.g_strPcIp)
            //            {
            //                modDefApp.g_CliWork.m_BDb.conMain.Close();
            //                MessageBox.Show("실행컴퓨터명[ " + modDefApp.g_CliWork.m_BDb.dtMain.Rows[0]["RUN_CPT_NM"].ToString() + ":" + modDefApp.g_CliWork.m_BDb.dtMain.Rows[0]["RUN_CPT_IP"].ToString() + " ]에" + modDefApp.CRLF + "해당 프로그램이 이미 실행되어 있습니다.", this.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            //                return false;
            //            }
            //        }
            //    }
            //    if ("" + modDefApp.g_CliWork.m_BDb.dtMain.Rows[0]["RUN_CHK_TYP"].ToString() != "IP")
            //    {
            //        if (!string.IsNullOrEmpty("" + modDefApp.g_CliWork.m_BDb.dtMain.Rows[0]["RUN_CPT_NM"].ToString()))
            //        {
            //            if ("" + modDefApp.g_CliWork.m_BDb.dtMain.Rows[0]["RUN_CPT_NM"].ToString() != modDefApp.g_strPcNm)
            //            {
            //                modDefApp.g_CliWork.m_BDb.conMain.Close();
            //                MessageBox.Show("실행컴퓨터명[ " + modDefApp.g_CliWork.m_BDb.dtMain.Rows[0]["RUN_CPT_NM"].ToString() + ":" + modDefApp.g_CliWork.m_BDb.dtMain.Rows[0]["RUN_CPT_IP"].ToString() + " ]에" + modDefApp.CRLF + "해당 프로그램이 이미 실행되어 있습니다.", this.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            //                return false;
            //            }
            //        }
            //    }
            //}

            //modDefApp.g_CliWork.m_BDb.BeginTrans();
            //modDefApp.g_CliWork.m_BDb.ParamsClear();

            //strSql = modDefApp.CRLF + "  UPDATE SVR_PRS_INF ";
            //strSql += modDefApp.CRLF + "    SET RUN_CPT_NM   =  " + modDefApp.g_CliWork.m_BDb.ParamsAdd(modDefApp.g_strPcNm);
            //strSql += modDefApp.CRLF + "      , RUN_CPT_IP   =  " + modDefApp.g_CliWork.m_BDb.ParamsAdd(modDefApp.g_strPcIp);
            //strSql += modDefApp.CRLF + "      , RUN_DT       =  " + modDateTime.SYSDATE;
            //strSql += modDefApp.CRLF + "      , STOP_DT      = Null ";
            //strSql += modDefApp.CRLF + "      , STOP_REQ_DT  = Null ";
            //strSql += modDefApp.CRLF + "      , STOP_REQ_YON = 'N' ";
            //strSql += modDefApp.CRLF + "      , STOP_USER_ID = Null ";
            //strSql += modDefApp.CRLF + "  WHERE SYS_GRP       =  " + modDefApp.g_CliWork.m_BDb.ParamsAdd(modDefApp.SYS_GRP);
            //strSql += modDefApp.CRLF + "    AND PRS_ID       =  " + modDefApp.g_CliWork.m_BDb.ParamsAdd(modDefApp.PRS_ID);

            //iCnt = modDefApp.g_CliWork.m_BDb.ExcuteNonQry_Par(ref strSql);

            //if (iCnt != 1)
            //{
            //    modDefApp.g_CliWork.m_BDb.trnMain.Rollback();
            //    MessageBox.Show("TABLE[SVR_PRS_INF] Update 실패.", this.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            //    return false;
            //}

            //modDefApp.g_CliWork.m_BDb.trnMain.Commit();

            ////01. 20161228 이길문 창고정보Get추가
            //modDefApp.g_CliWork.m_BDb.ParamsClear();

            //strSql = "";
            //strSql += modDefApp.CRLF + " SELECT A.* ";
            //strSql += modDefApp.CRLF + "   FROM WH_MST A ";
            //strSql += modDefApp.CRLF + "  WHERE A.WH_CTG = 'AA' ";
            //strSql += modDefApp.CRLF + "  ORDER BY A.WH_CD ";
            //iCnt = modDefApp.g_CliWork.m_BDb.ExcuteQry_Par(ref strSql);
            //if (iCnt < 0)
            //{
            //    modDefApp.g_CliWork.m_BDb.conMain.Close();
            //    return false;
            //}
            //if (iCnt == 0)
            //{
            //    modDefApp.g_CliWork.m_BDb.conMain.Close();
            //    MessageBox.Show("창고정보가 등록되어 있지 않습니다." + modDefApp.CRLF + "프로그램으로 실행 할 수 없습니다.", this.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            //    return false;
            //}

            //iWhCnt = -1;

            //modDefApp.g_strWH_TYP = new String[modDefApp.g_CliWork.m_BDb.dtMain.Rows.Count];
            //modDefApp.g_strWH_CD = new String[modDefApp.g_CliWork.m_BDb.dtMain.Rows.Count];
            //for (iFor = 0; iFor <= modDefApp.g_CliWork.m_BDb.dtMain.Rows.Count - 1; iFor++)
            //{
            //    iWhCnt += 1;
            //    modDefApp.g_strWH_TYP[iWhCnt] = modDefApp.g_CliWork.m_BDb.dtMain.Rows[iFor]["WH_CD"].ToString();
            //    modDefApp.g_strWH_CD[iWhCnt] = modDefApp.g_CliWork.m_BDb.dtMain.Rows[iFor]["WH_CD"].ToString();
            //}
            ////01. END

			modDefApp.g_CliWork.m_BDb.conMain.Close();

			return true;
		}

        #region 랙에 대한 체크 하는 함수(랙 위치) 
        /*
         * IsValidLocation 은 없앴다.
         *   CELL_MST 에서 BANK/BAY/LEV 로 셀을 찾아 랙 위치를 확인하던 함수다.
         *   이 현장은 재고관리(CELL_MST)를 쓰지 않아 확인할 근거가 없고,
         *   그 때문에 상위가 준 입고 작업이 전부 "도착 Location이 올바르지
         *   않습니다" 로 되돌아갔다.
         *   작업대(스테이션) 확인은 CV_DATA 를 보는 IsValidStation 이 한다.
         */
        #endregion       
        private void chkSimMode_CheckedChanged(object sender, EventArgs e)
        {
            string strLog = "";
            string strSql = "";
            modDefApp.g_CliWork.m_BDb.BeginTrans();
            modDefApp.g_CliWork.m_BDb.ParamsClear();
            if (this.chkSimMode.Checked == true)
            {
                //int nSIM_JOB_CNT = 2;       // 입출고대의 갯수만큼 !!
                string strLocation;// = new string[] {"01-001-01", "05-001-01"};
                string strSScNum;// = new string[] {"901", "903"};
                int nJobType = 1;
                string strLuggNum;// = new string[] {"9991", "9993"};
                string[] strDPosition = new string[] {"101", "107"};

                for (int i = 0; i < strDPosition.Length; i++)       // 입출고대의 갯수만큼 !!       
                {
                    strLocation = string.Format("{0:00}-001-01",(i * 4) + 1 );
                    strSScNum = string.Format("9{0:00}", (i * 2) + 1);
                    strLuggNum = string.Format("999{0:0}", (i * 2) + 1);

                    #region 작업이 존재하는지 Check
                    strSql = modDefApp.CRLF + "   SELECT  * ";
                    strSql += modDefApp.CRLF + "    FROM  JOB_MST";
                    strSql += modDefApp.CRLF + "   WHERE  WH_TYP = '" + modDefApp.WH_TYP + "'";
                    strSql += modDefApp.CRLF + "     AND  LUGG_NO = '" + strLuggNum + "'";

                    int iCnt = modDefApp.g_CliWork.m_BDb.ExcuteQry_Par(ref strSql);

                    if (iCnt < 0)
                    {
                        strLog = modDefApp.g_CliWork.m_BDb.ErrMsg + strSql;
                        modCmWork.ShowMsgClient(strLog, modDefApp.MSG_ERR);
                        return;
                    }

                    if (iCnt > 0)
                    {
                        //strLog = "시뮬레이션 모드 정보 업데이트에 실패 했습니다.";
                        //modCmWork.ShowMsgClient(strLog, modDefApp.MSG_ERR);
                        continue;
                    }
                    #endregion

                    #region 입고 작업 생성
                    modDefApp.g_CliWork.m_BDb.ParamsClear();
                    if (this.InsertJobMst(modDefApp.g_CliWork.m_BDb, strLuggNum, strDPosition[i], "00-000-00", strSScNum, strLocation, nJobType.ToString()) == false)
                    {
                        modDefApp.g_CliWork.m_BDb.RollbackTrans();
                        return;
                    }

                    #endregion

                }
            }

            modDefApp.g_CliWork.m_BDb.ParamsClear();

            bool bSimMode = this.chkSimMode.Checked;
            int nSimMode = Convert.ToInt32(bSimMode);

            strSql = modDefApp.CRLF + "   UPDATE  HOST_IF_LOG";
            strSql += modDefApp.CRLF + "     SET  SIM_MODE = '" + nSimMode.ToString() + "'";
            strSql += modDefApp.CRLF + "   WHERE  WH_TYP = '" + modDefApp.WH_TYP + "'";
            strSql += modDefApp.CRLF + "     AND  INS_DT = (SELECT INS_DT FROM HOST_IF_LOG ORDER BY INS_DT DESC LIMIT 1)";

            int iiCnt = modDefApp.g_CliWork.m_BDb.ExcuteNonQry_Par(ref strSql);

            if (iiCnt < 0)
            {
                strLog = modDefApp.g_CliWork.m_BDb.ErrMsg + strSql;
                modCmWork.ShowMsgClient(strLog, modDefApp.MSG_ERR);
                //MessageBox.Show(strLog);
                //this.chkSimMode.Checked = !this.chkSimMode.Checked;
                modDefApp.g_CliWork.m_BDb.RollbackTrans();
                return;
            }

            if (iiCnt != 1)
            {
                strLog = "시뮬레이션 모드 정보 업데이트에 실패 했습니다.";
                modCmWork.ShowMsgClient(strLog, modDefApp.MSG_ERR);
                //MessageBox.Show(strLog);
                //this.chkSimMode.Checked = !this.chkSimMode.Checked;
                modDefApp.g_CliWork.m_BDb.RollbackTrans();
                return;
            }
            string strTemp = bSimMode ? "시작 했습니다." : "종료 했습니다.";
            strLog = "시뮬레이션 모드 " + strTemp;
            MessageBox.Show(strLog);
            modDefApp.g_CliWork.m_BDb.CommitTrans();

        }
	}
}
