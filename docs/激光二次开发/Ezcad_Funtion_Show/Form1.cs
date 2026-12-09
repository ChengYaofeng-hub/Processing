using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Runtime.InteropServices;

namespace Ezcad_Funtion_Show
{
    public partial class Form1 : Form
    {
        public Form1()
        {
            InitializeComponent();
        }

   
        private void button1_Click(object sender, EventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            dlg.Filter = "Ezd files (*.ezd)|*.ezd";
            if (dlg.ShowDialog() == DialogResult.OK)
            {
                textBox1.Text = dlg.FileName;
                if (MarkEzdDll.LoadEzdFile(textBox1.Text) != 0)
                {
                    MessageBox.Show("打开Ezd文件" + textBox1.Text + "失败!");
                }
                ShowPreviewBmp();
            }
        }


        public void ShowPreviewBmp()
        {
            int w = pictureBox1.Size.Width;
            int h = pictureBox1.Size.Height;
            if (w > h)
            {
                w = h;
            }
            else
            {
                h = w;
            }
            pictureBox1.Image = MarkEzdDll.GetCurPreviewImage(w, h);
        }
        private void Form1_Load(object sender, EventArgs e)
        {
            try
            {
                String dir = Application.StartupPath;
                int nErr = MarkEzdDll.Initialize(dir, false);
                MessageBox.Show("Initial="+nErr.ToString());
                
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
                this.Close();
            }
        }

        private void button2_Click(object sender, EventArgs e)
        {
            if (!backgroundWorker1.IsBusy)
            {
                this.Text = "Marking";
                backgroundWorker1.RunWorkerAsync();
            }
            else
            {
                MarkEzdDll.StopMark();
            }

        }

        private void backgroundWorker1_DoWork(object sender, DoWorkEventArgs e)
        {
            int nErr = MarkEzdDll.Mark(false);
            MessageBox.Show("Mark=" + nErr.ToString());
        }

        private void backgroundWorker1_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e)
        {
            this.Text = "";
            MessageBox.Show("Finish");
        }

        private void Form1_FormClosed(object sender, FormClosedEventArgs e)
        {
            MarkEzdDll.Close();
        }

        private void button4_Click(object sender, EventArgs e)
        {
            MarkEzdDll.SetDevCfg();
        }

    

        private void button3_Click(object sender, EventArgs e)
        {

          MarkEzdDll.ChangeTextByName(textBox2.Text, textBox3.Text);
            ShowPreviewBmp();

        }

        private void button5_Click(object sender, EventArgs e)
        {
            MarkEzdDll.AddCurveToLib(new double[5, 2] { { 0, 0 }, { 0, 10 }, { 10, 10 }, { 10, 0 }, { 0, 0 } }, 5, "AAA", 0,0);

            MarkEzdDll.AddCurveToLib(new double[5, 2] { { 1,1 }, { 1, 9 }, { 9, 9 }, { 9, 1 }, { 1, 1 } }, 5, "BBB", 0, 0);
            //群组A,B
            MarkEzdDll.GroupEnt("AAA", "BBB", "CCC", 0);
            //使用填充参数填充C
            MarkEzdDll.HatchEnt("CCC", "CCC");
            ShowPreviewBmp();
        }

        private void button6_Click(object sender, EventArgs e)
        {
            MarkEzdDll.SetRotateMoveParam(5, 10, 0, 0, 0);
        }

        private void button7_Click(object sender, EventArgs e)
        {
           
            MarkEzdDll.SetRotateMoveParam(0, 0, 0, 0, Math.PI/12d);
        }

        private void pictureBox1_Click(object sender, EventArgs e)
        {

        }

        bool m_bUserStop = false;
        private void button8_Click(object sender, EventArgs e)
        {
            if (backgroundWorker2.IsBusy)
            {
                m_bUserStop = true;
                MarkEzdDll.StopMark();
            }
            else
            {
                this.Text = "Reding";
                backgroundWorker2.RunWorkerAsync();
            }
        }

        private void backgroundWorker2_DoWork(object sender, DoWorkEventArgs e)
        {
            string EntName = textBox2.Text;
            bool ShowContour = checkBox1.Checked;
            if (string.IsNullOrEmpty(EntName))
            {
                ushort EntCount = MarkEzdDll.GetEntityCount();
                while (!m_bUserStop)
                {
                    for (int i = 0; i < EntCount; i++)
                    {
                        EntName = MarkEzdDll.GetEntityNameByIndex(i);
                        if (!string.IsNullOrEmpty(EntName))
                        {
                            MarkEzdDll.RedLightMarkByEnt(EntName, ShowContour);
                        }
                    }
                }
            }
            else
            {
                while (!m_bUserStop)
                {
                  
                   MarkEzdDll.RedLightMarkByEnt(EntName, ShowContour);
                      
                }
            }
            m_bUserStop = false;
        }

        private void backgroundWorker2_RunWorkerCompleted(object sender, RunWorkerCompletedEventArgs e)
        {
            this.Text = "";
        }
    }

    public class MarkEzdDll
    {
             
        /// <summary>
        /// 初始化函数库
        /// PathName 是MarkEzd.dll所在的目录
        /// </summary>     
        [DllImport("MarkEzd", EntryPoint = "lmc1_Initial2", CharSet= CharSet.Unicode,CallingConvention = CallingConvention.StdCall)]
        public static extern int Initialize(string PathName,bool bTestMode);

        [DllImport("MarkEzd", EntryPoint = "lmc1_SetDevCfg", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
        public static extern int SetDevCfg();
       


             
        [DllImport("MarkEzd", EntryPoint = "lmc1_Close",CharSet= CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
        public static extern int Close();

      
        [DllImport("MarkEzd", EntryPoint = "lmc1_LoadEzdFile", CharSet= CharSet.Unicode,CallingConvention = CallingConvention.StdCall)]
        public static extern int LoadEzdFile(string FileName);

        
        [DllImport("MarkEzd", EntryPoint = "lmc1_Mark",CharSet= CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
        public static extern int Mark(bool Fly);


        [DllImport("MarkEzd", EntryPoint = "lmc1_RedLightMarkByEnt", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
        public static extern int RedLightMarkByEnt(string EntName, bool bContour);

        [DllImport("MarkEzd", EntryPoint = "lmc1_ChangeTextByName", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
        public static extern int ChangeTextByName(string EntName, string NewText);


        [DllImport("MarkEzd", EntryPoint = "lmc1_GetEntityCount", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
        public static extern ushort GetEntityCount();

        [DllImport("MarkEzd", EntryPoint = "lmc1_StopMark", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
        public static extern int StopMark();


        [DllImport("MarkEzd", EntryPoint = "lmc1_GetEntityName", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
        internal static extern int lmc1_GetEntityNameByIndex(int nEntityIndex, StringBuilder entname);

        /// <summary>
        /// 得到指定索引号的对象的名称。
        /// </summary>     
        public static string GetEntityNameByIndex(int nEntityIndex)
        {
            StringBuilder str = new StringBuilder("", 255);
            lmc1_GetEntityNameByIndex(nEntityIndex, str);
            return str.ToString();
        }

        /// <summary>
        /// 向数据库添加一条曲线对象
        /// 注意PtBuf必须为2维数组,且第一维为2,如 double[5,2],double[n,2],
        /// ptNum为PtBuf数组的第2维,如PtBuf为double[5,2]数组,则ptNum=5
        /// strEntName 添加曲线对象名称
        /// bHatch 如果是闭合曲线是否填充 1填充 0不填充
        /// </summary> 
        [DllImport("MarkEzd", EntryPoint = "lmc1_AddCurveToLib", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
       public static extern int AddCurveToLib([MarshalAs(UnmanagedType.LPArray)] double[,] PtBuf, int ptNum, string strEntName, int nPenNo, int bHatch);

      
       [DllImport("MarkEzd", EntryPoint = "lmc1_GroupEnt", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
       public static extern int GroupEnt(string strEntName1, string strEntName2, string strGroupName, int nGroupPen);

       [DllImport("MarkEzd", EntryPoint = "lmc1_HatchEnt", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
       public static extern int HatchEnt(string strEntName, string strHatchEntName);

        [DllImport("gdi32.dll")]
        internal static extern bool DeleteObject(IntPtr hObject);



        [DllImport("MarkEzd", EntryPoint = "lmc1_GetPrevBitmap2", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
        internal static extern IntPtr GetCurPrevBitmap(int bmpwidth, int bmpheight);
      
       
        public static Image GetCurPreviewImage(int bmpwidth, int bmpheight)
        {
            IntPtr pBmp = GetCurPrevBitmap(bmpwidth, bmpheight);
            Image img = Image.FromHbitmap(pBmp);
            MarkEzdDll.DeleteObject(pBmp);
            return img;
        }


        /// <summary>
        /// 设置数据库的所有对象的旋转参数,不影响数据的显示,只是加工时才对对象进行旋转
        /// dMoveX x方向移动距离
        /// dMoveY y方向移动距离
        /// dCenterX旋转中心的x坐标
        /// dCenterY旋转中心的y坐标      
        /// dRotateAng为旋转角度,单位为弧度值
        /// </summary> 
        [DllImport("MarkEzd", EntryPoint = "lmc1_SetRotateMoveParam", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
        public static extern void SetRotateMoveParam(double dMoveX, double dMoveY, double dCenterX, double dCenterY, double dRotateAng);




    }
}
