import type {LessonId} from './catalog'
export type Lecture={id:string;title:string;provider:string;youtube:string;course:string;lesson:LessonId;description:string;checkpoint?:string;source?:string}
export const lectures:Lecture[]=[
 {id:'markets-intro',title:'Introduction to financial markets',provider:'MIT OpenCourseWare · Jake Xia',youtube:'z4p87TPCnQc',course:'markets',lesson:'marketBasics',description:'Explore financial instruments, participants, and the role of markets.',source:'https://ocw.mit.edu/courses/18-642-topics-in-mathematics-with-applications-in-finance-fall-2024/resources/18642-lecture-1-part-2-version-2_mp4/'},
 {id:'stocks-bonds-v1',title:'Bonds vs. stocks',provider:'Khan Academy',youtube:'rs1md3e4aYU',course:'markets',lesson:'stocks',description:'Distinguish ownership claims and debt claims.',checkpoint:'stocks-bonds-v1'},
 {id:'compound',title:'Introduction to compound interest',provider:'Khan Academy',youtube:'Rm6UdfRs3gw',course:'math',lesson:'compoundInterest',description:'Understand how reinvested interest grows a balance.'},
 {id:'discount',title:'Present value and discounted cash flow',provider:'Khan Academy',youtube:'6WCfVjUTTEY',course:'math',lesson:'presentValue',description:'Discount future payments to today.',source:'https://www.khanacademy.org/v/present-value-4-and-discounted-cash-flow'},
 {id:'bonds-v1',title:'Introduction to bonds',provider:'Khan Academy',youtube:'Qh-M3_L4xYk',course:'fixed',lesson:'bondBasics',description:'Debt financing and promised bond cash flows.',checkpoint:'bonds-v1'},
 {id:'bond-yield',title:'Relationship between bond prices and interest rates',provider:'Khan Academy',youtube:'I7FDx4DPapw',course:'fixed',lesson:'bondPricing',description:'Explore why fixed cash flows are worth less when yields rise.'},
 {id:'portfolio',title:'Portfolio management',provider:'MIT OpenCourseWare · Jake Xia',youtube:'o7OnkMdmjLg',course:'portfolio',lesson:'portfolioDiversification',description:'Asset allocation, sizing, risk, constraints and portfolio theory.'},
 {id:'call-payoff',title:'Call payoff diagram',provider:'Khan Academy',youtube:'MZQxeQYQCUg',course:'options',lesson:'call',description:'Visualize the payoff of a long call at expiry.'},
 {id:'rate-history',title:'Interest rates and bond returns in 2022',provider:'Aswath Damodaran',youtube:'N7M2fKroRRo',course:'fixed',lesson:'duration',description:'Historical analysis of the bond-market losses and rising discount rates of 2022.',source:'https://aswathdamodaran.blogspot.com/2023/01/data-update-3-for-2023-inflation-and.html'}
]
