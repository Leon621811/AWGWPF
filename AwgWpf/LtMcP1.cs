using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Leetro
{



    //通用数据结构，作为Multi类的接口的形参结构，可以表示以下任意一种信息：
    //轴号、目标位置、目标速度、加速度、加加速度、运动方向、原点偏移、回零模式
    //回零粗定位速度、回零精定位速度、急停模式
    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Ansi)]
    /// <summary>通用轴参数：dbParameter/nParameter 各 8 个槽，按接口约定承载轴号、位置、速度等。</summary>
    public struct AXES_PARAMETER
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public double[] dbParameter;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public int[] nParameter;
    }

    [StructLayout(LayoutKind.Sequential, Pack =4, CharSet =CharSet.Ansi)]
    /// <summary>轴组位置：dbPos 最多 8 个轴的坐标。</summary>
    public struct AXES_GROUP_POS
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public double[] dbPos;
    }

    



    //用户指令参数数据结构
    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Ansi)]
    /// <summary>用户指令参数：dwNum 为参数个数，chParam 为 512 字节原始参数缓冲。</summary>
    public struct MC_CMD_PARAM
    {
        public UInt32 dwNum;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 512)]
        byte[] chParam; //参数缓冲
    }


    //用户指令数据结构
    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Ansi)]
    /// <summary>用户指令结构：含指令码、返回值与输入/输出参数缓冲。</summary>
    public struct MC_CMD_INFO
    {
        public UInt32 dwCmdCode;       //指令编码
        public Int32 nCmdNo;           //初始化功能块的顺序号（保留）
        public Int32 nCmdRtn;          //下级返回值：0-结束执行，成功，1-正在执行，-1-出错（保留）
        public Int32 nDrvParaInNum;    //传到驱动层的输入数据长度（保留）
        public MC_CMD_PARAM tParamIn;  //输入参数
        public MC_CMD_PARAM tParamOut; //输出参数
    }

    

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    /// <summary>轴状态位（Pack=1，各字段为 1 字节 bool）：错误停/禁用/停止中/回零中/静止/离散/连续运动。</summary>
    public struct MC_STATUS
    {
        [MarshalAs(UnmanagedType.I1)]
        public bool bErrorStop;
        [MarshalAs(UnmanagedType.I1)]
        public bool bDisabled;
        [MarshalAs(UnmanagedType.I1)]
        public bool bStopping;
        [MarshalAs(UnmanagedType.I1)]
        public bool bHoming;
        [MarshalAs(UnmanagedType.I1)]
        public bool bStandstill;
        [MarshalAs(UnmanagedType.I1)]
        public bool bDiscreteMotion;
        [MarshalAs(UnmanagedType.I1)]
        public bool bContinuousMotion;

    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    /// <summary>轴详细信息位：原点/正负限位/软限位/仿真/通信就绪/上电/已回零/报警等标志。</summary>
    public struct MC_AXISINFO
    {
        [MarshalAs(UnmanagedType.I1)]
        public bool bHomeAbsSwitch;
        [MarshalAs(UnmanagedType.I1)]
        public bool bLimitSwitchPos;
        [MarshalAs(UnmanagedType.I1)]
        public bool bLimitSwitchNeg;
        [MarshalAs(UnmanagedType.I1)]
        public bool bSWLimitSwitchPos;
        [MarshalAs(UnmanagedType.I1)]
        public bool bSWLimitSwitchNeg;
        [MarshalAs(UnmanagedType.I1)]
        public bool bSimulation;
        [MarshalAs(UnmanagedType.I1)]
        public bool bCommunicationReady;
        [MarshalAs(UnmanagedType.I1)]
        public bool bReadyForPowerOn;
        [MarshalAs(UnmanagedType.I1)]
        public bool bPowerOn;
        [MarshalAs(UnmanagedType.I1)]
        public bool bIsHomed;
        [MarshalAs(UnmanagedType.I1)]
        public bool bAxisWarning;

    }

    /// <summary>Touch Probe 锁存触发配置：设备、锁存器、触发模式、信号源与边沿电平。</summary>
    public struct MC_TRIGGER_REF
    {
        public ushort wDevice;     //设备选择,0-驱动器,1-控制器,V1.0只支持驱动器锁存
        public ushort wLatchID;    //锁存器ID号，0-Touch Probe1,1-Touch Probe2.
        public ushort wTimeMode;   //触发时间模式,0-单次触发，1-连续触发
        public ushort wInput;      //锁存信号源，0-驱动器输入口，1-驱动器编码器的Z脉冲
        public ushort wLevelType;  //触发信号电平，D0：0-禁止上升沿触发，1-使能上升沿触发; D1：0-禁止下降沿触发，1-使能下降沿触发
    }

    /// <summary>停止模式：立即停 / 立即停并清偏差计数 / 立即停并 Servo Off。</summary>
    public enum MC_STOP_MODE
    {
        mcImmediateStop = 0,    //0：立即停止
        mcImmediateStopFERset,//1：立即停止，并将偏差计数器清零
        mcImmediateStopServeoOff,//2立即停止，并Servo OFF
    };

    /// <summary>
    /// 乐创 LtMcP1.dll 的原始 P/Invoke 声明与数据结构（保留自官方 C# 封装 SDK）。
    /// 实际业务代码使用 Services / Motion / Io / Sensor 中的封装，本类仅作 API 签名对照留存。
    /// 结构体字段的 Pack/CharSet/MarshalAs 必须与厂商头文件逐字节一致，否则跨语言调用会错位。
    /// </summary>
    public class LtMcP1
    {

        //初始化相关接口函数
        [DllImport("LtMcP1.dll", EntryPoint = "LMC_Init", CharSet = CharSet.Auto , CallingConvention = CallingConvention.Cdecl )]
        public extern static Int32 LMC_Init();

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_Exit", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_Exit();

        //[DllImport("LtMcP1.dll", EntryPoint = "LMC_LoadConfigurefile", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        //public extern static Int32 LMC_LoadConfigurefile(IntPtr FileName);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_LoadConfigurefile", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_LoadConfigurefile(byte[] FileName);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetOutMode", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetOutMode(int Axis, int Mode, int Logic);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetDir", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetDir(int Axis, int Dir);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_EnableEl", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_EnableEl(int Axis,int Flag);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_EnableOrg", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_EnableOrg(int Axis, int Flag);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_EnableAlm", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_EnableAlm(int Axis, int Flag);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetElLogic", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetElLogic(int Axis, int Level);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetOrgLogic", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetOrgLogic(int Axis, int Level);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetAlmLogic", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetAlmLogic(int Axis, int Level);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_EnableSysAlm", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_EnableSysAlm(int Card, int Flag);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetSysAlmLogic", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetSysAlmLogic(int card ,int Level);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_CheckSysAlarm", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_CheckSysAlarm(int Card,out int Status);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetPosition", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetPosition(int Axis, bool Relative,double Pos);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetEncoderMode", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetEncoderMode(int Axis, int Mode, int Mul, int Count);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_GetEncoder", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_GetEncoder(int Axis, out int Count);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetEncoder", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetEncoder(int Axis, int Count);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_MultiMove", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_MultiMove(int AxisNum, AXES_PARAMETER Axes, AXES_PARAMETER AxesPos, AXES_PARAMETER AxesVel, AXES_PARAMETER AxesAcc, AXES_PARAMETER AxesDec, AXES_PARAMETER AxesJerk, int Mode);

       

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_MoveAbsolute", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_MoveAbsolute(int Axis, double Pos, double vel, double acc, double dec, double jerk);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_MoveRelative", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_MoveRelative(int Axis, double Pos, double vel, double acc, double dec, double jerk);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_MoveVelocity", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_MoveVelocity(int Axis, double vel, double acc, double dec, double jerk, int dir);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_MultiVelocity", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_MultiVelocity(int Axis, AXES_PARAMETER Axes, AXES_PARAMETER AxesVel, AXES_PARAMETER AxesAcc, AXES_PARAMETER AxesDec, AXES_PARAMETER AxesJerk, AXES_PARAMETER AxesDir);

       

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_MultiHome", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_MultiHome(int Axis, AXES_PARAMETER AxesNo, AXES_PARAMETER AxesOffset, AXES_PARAMETER AxesMode, AXES_PARAMETER AxesVel, AXES_PARAMETER AxesAcc, AXES_PARAMETER AxesDec);

        

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_HomeWithParameter", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_HomeWithParameter(int Axis, double offset, int mode, double switchvelocity, double zerovelocity, double jerk);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_MoveLinearRelative", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_MoveLinearRelative(int tGroup, AXES_GROUP_POS AxesPos, double vel,double acc,double dec,double jerk);


        [DllImport("LtMcP1.dll", EntryPoint = "LMC_MoveLinearAbsolute", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_MoveLinearAbsolute(int Axis, AXES_GROUP_POS AxesPos, double vel, double acc, double dec, double jerk);


        [DllImport("LtMcP1.dll", EntryPoint = "LMC_MoveLinear", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_MoveLinear(int AxisNum, AXES_PARAMETER Axes, AXES_PARAMETER AxesPos, double Start, double Vel, double Acc, double Dec, double Jerk, int Mode);


       
        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ImmediateStop", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ImmediateStop(int Axis);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_Stop", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_Stop(int Axis,double Dec, double jerk);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_MultiImmediateStop", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_MultiImmediateStop(int AxisNum, AXES_PARAMETER Axes, MC_STOP_MODE tMode);

       
        [DllImport("LtMcP1.dll", EntryPoint = "LMC_MultiStop", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_MultiStop(int AxisNum, AXES_PARAMETER Axes, AXES_PARAMETER AxesDec, AXES_PARAMETER AxesJerk);

        

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetOverride", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetOverride(int tAxis, double VelFactor, double AccFactor, double JerFactor);



        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadByte", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadByte(int CardN, int ByteNo,out int value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadDigitalInput", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadDigitalInput(int CardNo,int bitno, out int value );

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetInputLogic", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetInputLogic(int card, int bitno,int falg);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_WriteDigitalOutput", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_WriteDigitalOutput(int Slaveno,int bitno,int value );

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_WriteByte", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_WriteByte(int Slaveno, int byteno, int value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadOutputByte", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadOutputByte(int Card, int ByteNo, out int Value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadAnalogOutput", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadAnalogOutput(int SlaveNo, int ByteNo, out int value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadAnalogInput", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadAnalogInput(int SlaveNo, int ByteNo, out int value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_WriteAnalogOutput", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_WriteAnalogOutput(int SlaveNo, int ByteNo,  int value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadSpecialInput", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadSpecialInput(int Card, int Dwordno,out int value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadDigitalSpecialInput", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadDigitalSpecialInput(int card, int bitno,out int value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadAxisINP", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadAxisINP(int Axis, out int value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadAxisSRDY", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadAxisSRDY(int Axis, out int value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_WriteAxisRST", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_WriteAxisRST(int Axis, int status);

        [DllImport("LtMcP1.dll", EntryPoint = "WriteAxisCL", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 WriteAxisCL(int Axis, int status);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_WriteAxisSERVEON", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_WriteAxisSERVEON(int Axis, int status);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetBacklash", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetBacklash(int tAxis, double CompDis, double CompVel);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_StartBacklash", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_StartBacklash(int tAxis);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_EndBacklash", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_EndBacklash(int tAxis);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_UpdatePosition", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_UpdatePosition(int tAxis, bool Relative, double Position);

      
        [DllImport("LtMcP1.dll", EntryPoint = "LMC_EnableLeadscrewComp", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_EnableLeadscrewComp(int Axis, int Enable);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetLeadscrewComp", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetLeadscrewComp(int Axis, int Num, double StartPos, double LenPos, double[] CompPos, double[] CompNeg); ////////??????????????????????????
     

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetHandwheelMode", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetHandwheelMode(int Wheelno, int Axis, int Mode, int Multiplem, int Enable);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_GetHandwheelMode", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_GetHandwheelMode(int Wheelno, int Axis, out int Mode, out int Multiple);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_TouchProbe", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_TouchProbe(int tAxis, MC_TRIGGER_REF tTrigger);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_AbortTrigger", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_AbortTrigger(int tAxis, MC_TRIGGER_REF tTrigger);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadTouchProbeStatus", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadTouchProbeStatus(int tAxis, MC_TRIGGER_REF tTrigger, out int Status, out double Probe1RisePos, out double Probe1FallPos, out double Probe2RisePos, out double Probe2FallPos);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_GetMaxAxe", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_GetMaxAxe();

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_GetBoardNum", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_GetBoardNum();

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_GetAxis", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_GetAxis(int Card, out int num);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_CheckIC", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_CheckIC(int Card, out int Value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadActualPosition", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadActualPosition(int tAxis, out double Pos);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadProfile", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadProfile(int Axis, out double Vl, out double Vh, out double Acc, out double Dec, out double Jerk);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadVectorProfile", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadVectorProfile(int Group, out double Vl, out double Vh, out double Acc, out double Dec, out double Jerk);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadActualVelocity", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadActualVelocity(int tAxis, out double Vel);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadCurDir", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadCurDir(int Axis, out int Dir);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadAxisStatus", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadAxisStatus(int Axis, out int Status);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadStatus", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.StdCall)]
        public extern static Int32 LMC_ReadStatus(int Axis,out MC_STATUS Status);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadAxisInfo", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadAxisInfo(int Axis, out MC_AXISINFO Status);


        [DllImport("LtMcP1.dll", EntryPoint = "LMC_WriteProtectedRetainValue_ex", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_WriteProtectedRetainValue_ex(int Cardno, int Piece, int No, int Data, int Password);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadProtectedRetainValue_ex", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadProtectedRetainValue_ex(int Cardno, int Piece, int No, out int Data, int Password);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ClearProtectedRetainlValue_ex", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ClearProtectedRetainlValue_ex(int Cardno, int Piece, int Password);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_WriteRetainValue_ex", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_WriteRetainValue_ex(int Cardno, int Piece, int No, int Data);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadRetainValue_ex", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadRetainValue_ex(int Cardno, int Piece, int No, out int Data);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ClearRetainValue_ex", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ClearRetainValue_ex(int Cardno, int Piece);


        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadLastLog", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadLastLog(int src, out byte chLogType, out uint dwLog, out byte[] pchAttachInfo, out uint dwInfoLenBytes);
        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadLastLog", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadLastLog(int src, out byte chLogType, out uint dwLog, IntPtr pchAttachInfo, out uint dwInfoLenBytes);


        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadLog", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadLog(int src, int no, out byte chLogType, out uint dwLog, IntPtr pchAttachInfo, out uint dwInfoLenBytes);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadLog", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadLog(int src, int no, out byte[] chLogType, out uint dwLog, out byte[] pchAttachInfo, out uint dwInfoLenBytes);


        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ResetLog", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ResetLog();

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadVersion", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadVersion(int Id, out uint[] Version, out int Num);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadVersion", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadVersion(int Id, IntPtr Version, out int Num);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ComparePulse", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ComparePulse(int Axis, int Pulsetype, int Level, int Time);


        [DllImport("LtMcP1.dll", EntryPoint = "LMC_CompareData", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_CompareData(int Axis, int Source, int PulseType, int StartLevel, int Time, double Position, int PosNo);


        [DllImport("LtMcP1.dll", EntryPoint = "LMC_CompareLinearPosition", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_CompareLinearPosition(int Axis, int Source, int PulseType, int StartLevel, int Number, double StartPos, double Interval, int Time);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadCompareStatus", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadCompareStatus(int Axis, out int Count);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_CompareStop", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_CompareStop(int Axis);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_EnableServoInput", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_EnableServoInput(int Axis, int Enable);


        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetServoInputLogic", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetServoInputLogic(int Axis, int Flag);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_WriteParameter", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_WriteParameter(int Axis, int Number, double Value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadParameter", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadParameter(int Axis, int Number, out double Value);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_GroupStop", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_GroupStop(int Group, double Dec, double Jerk);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_GroupImmediateStop", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_GroupImmediateStop(int Group);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetCompareOutput", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetCompareOutput(int Axis, int CmpOut);


        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetMaxSpeed", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetMaxSpeed(int Axis, double Speed);

        

        
        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetInputFilter", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetInputFilter(int Card, int BitNo, int Time);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_SetSpecialInputFilter", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_SetSpecialInputFilter(int Card, int BitNo, int Time);


        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadInputFilter", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadInputFilter(int Card, int BitNo, out int Time);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadSpecialInputFilter", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadSpecialInputFilter(int Card, int BitNo, out int Time);


        //XINZENG
        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadSpecialInputPhysicalStatus", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadSpecialInputPhysicalStatus(int Card, int Dwordno, out int Status);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadInputPhysicalStatus", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadInputPhysicalStatus(int Card, out int Status);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadCardType", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadCardType(int Card, out int Type);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadCardFpga", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadCardFpga(int Card, out int Type);


        [DllImport("LtMcP1.dll", EntryPoint = "LMC_WriteAxisReg", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_WriteAxisReg(int Axis, int nRegAddr,int  Data);

               
        [DllImport("LtMcP1.dll", EntryPoint = "LMC_KeepCardStatus", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_KeepCardStatus(int Card, int Flag);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadAxisRST", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadAxisRST(int Axis, out int Status);

        [DllImport("LtMcP1.dll", EntryPoint = "LMC_ReadAxisSERVEON", CharSet = CharSet.Auto, CallingConvention = CallingConvention.Cdecl)]
        public extern static Int32 LMC_ReadAxisSERVEON(int Axis, out int Status);



    }
}
