using System;

namespace ProAtmos.Dsp;

internal static class KemarData
{
    public static string Get(int elevation, int azimuth) => (elevation, azimuth) switch
    {
        (0, 0) =>
            "BQAFAAAAAAD3//f/GQAZANT/1P9AAEAAoP+g/34AfgBP/0//2gDaAP3+/f4sASwBn/+f/zQYNBjzD/MPAdsB2/0T/RPm9ub2PO08" +
            "7RsxGzHQAdABigyKDMY5xjlgEmASpd2l3ZYJlgn6EfoR4tji2PTr9OseBR4F8fbx9sHxwfFj/2P/VAFUARX/Ff/V/dX92QDZAA8D" +
            "DwMv/S/9Uf5R/ln8WfxA/ED87v/u/xQAFAAE/gT+9wD3AB3+Hf46/Tr9cv9y/yD6IPrK+Mr46/rr+nr6evq4+7j7Wvxa/Kz7rPst" +
            "/S39Sf9J/93+3f6T/pP+PP88/wr/Cv9i/2L/Jv8m/zf/N/9V/1X/O/87//L+8v6b/pv+lf6V/oH+gf6H/of+Rf5F/l3+Xf61/rX+" +
            "sf6x/iv/K/9E/0T/W/9b/0b/Rv8W/xb/6/7r/jP/M/90/3T/Nf81/2f/Z/9G/0b/ff99/7P/s/+a/5r/l/+X/6//r/+3/7f/Wf9Z" +
            "/x//H/96/3r/tv+2/+P/4/+//7//rf+t/73/vf+P/4//wP/A/8f/x//t/+3/DgAOAM7/zv+t/63//v/+/zkAOQAqACoAFgAWAA8A" +
            "DwAbABsA5v/m/7b/tv/r/+v/+f/5/9//3/8AAAAAPQA9AEIAQgBRAFEAXgBeAEwATABZAFkAWQBZAC0ALQA=",
        (0, 15) =>
            "AQAwAAAA0v/8/y8ABQDR//z/GQAAAAYAAgCu//X/rwAVAPH+1P87AT4AEAik/1cvcACm4nP/dei0AHsdBQEE0Y0TbCx6BT0jROtU" +
            "8Q0P1kOY9bE0F/kT13oeLOmrAyApRA7A4FYnadaFDmoGRu6P+jYGfu7XCK74UumzAiryL/6kASP8WPqA/GH2uwil/uD+awCl/Wb+" +
            "lwAH/R73KAAD+i8A4gEh/kUA9v+pAIH+SAJ6/fr6Sf8+/7j/Cf5X/8X11ABC9eT9mfak/Lv3I/5Z/Fr8d/26+9v85fxv/5X87gBR" +
            "/fT+Ev4k/0j9I/+G/Ij/3PxoABL94P93/dL/0f0wALP9JwB9/mL/rf5A/2n+7f5Y/tX+C/5i/lT+Av6E/k/+h/5Y/vT+dv4o/+7+" +
            "IP/j/hv/O/8y/0b/Lv/4/k7/C/9D/6//L/9n/0D/lP8e/7b//v4+/y//gf8f/0//Tf8J/3//Tf93/9L/fP+K/4v/Zv9y/4//R/8T" +
            "AGz/VABE/0cAOf/D/0f/xP+b/8j/zf/K/8//8f+9/8//h/8cAI//5f9//3f/p/+d/7z//P/l/xkAFgAIAOT/7f/i/+b/+P8EABcA" +
            "yP8bAN//AAAoAAAA1f/7/+n/BgAZAOr/SADj/2UAyv+vAK3/swDr/3wAAgCGAAYATwAXAC0ANABZADQAUQA=",
        (0, 30) =>
            "AABuAAAAbf///6MAAwA1////yQAAADb/AQDTAAAA8f4AAKIVBAAzMPn/qdIPAEPv5//3BSgAOu7F/6g4QwC2A8T/ohpeAD9ZogBt" +
            "B7MMV9DfBY0LG/ObCMoIMNGr+xTxg/qC99wStPdGBZH2iQkP+QMbdAUgEOP7Rfeg+XcDzgKICWEFRvRd99P13PtHAP76Rvxg+tv4" +
            "cwDj/OYAr/4OAlX/ggPM/ef9nP+J/TcBXP2b/7HxGADP8EP/Zvlv/hb55v8S+rz/z/zP/nr9HQBw/xj/6v98/iP/8f5E/xL9nv8O" +
            "/Kr+xfzk/2r8BwBR/C4AyfxLAKz8AwCX/L3/o/xL/4X82v7A/Fv/YP1Z/+T9+P4l/lz+X/6B/nX+Y/5t/qH+Wf4R/1z+CP9o/lv/" +
            "kP4Z/xb/9f58/yj/c/8FAFX/vv9Q/8j/O/9A/zn/7P5C/0r/P/9B/yH/PP8P/6j/7f6h/w3/b/8h/3X/I//t/z7/eAAs/5AAM/9f" +
            "AEX/1P9b/87/Zf+7/43/8/+g//j/f/8JAHH/EgCB/27/jf8u/57/uv+e/xkApv86AKH/JQCc//j/m//J/6f/w//N/7f/3v8AAMb/" +
            "EgCy/9D/2f8FANn/OADN/1oA0P9wAOT/pwAEAHgABgBLAAUASAAKAGMA//+uAOT/0QDY/6YA6/+cAPT/eAA=",
        (0, 90) =>
            "/v9SAgAA/vz9/88D//9q+///2jP//+0n//+fkv//kPsAAAk4//8g/AAAXg0AAM9U//+qKwEAAcYAAD4KAABLKAAAzAX9/+jxAABJ" +
            "8v7/WesDAM76AACkAf3/iu4HANfwDwAq8gEA2/wCANf4EADB++X/hAP//+X+pwB9/6ECUfxRAc76MwFG9qEE7PuxAT35RALh+UYE" +
            "q/rKASH4rgJP+4IDw/tkBqf9lg8Y/aIT3P5mCj/8FgND/E4D0PwiAe/8AP0F/zX81/+3+0b+SPpn/vX6Zv94+0MAG/wRAHj8nf6O" +
            "/Ib9bP2S/Yr9nv3G/c79Gv40/yr+vP7Z/eP+9P0+/hT+K/+a/d3/uf3T/4H9SwCw/UcAtP2a/4j9SP/7/S//9/0a/xb+0v8G/mIA" +
            "K/63/0j+Nv8d/rH/I/4EAPj9CAAZ/gkAB/5CADv+wP+A/sr/j/6q/83+sv+x/jUAzP5sANH+KQDc/sL/z/44/+b+gv8z//7/Nv+C" +
            "AEP/wQA7/1QAWv+I/3T/7v5X/6P/KP9NACX/fgBF//H/Sf/I/1H/gv9S/4v/Sf8MAGf/SABh/0gATP/W/2P/jv9+/4b/oP8DAJX/" +
            "oQB+/8gAbv+PAHL/NQCK/zIAg/+vAIr/0gB6/8AAff+DAI7/XACM/0sAmP94AIn/uwCs/6kA2f9zAPv/WwA=",
        (0, 110) =>
            "///B/v//2AEAAFL9AAB6AwAAUf4BAJg9AADJ/wAAZZ4BACMgAAAbKAAAhfUAAIchAQC/SgAADvMBAGnZAwC1LgAA+SkCADL5AQBR" +
            "7QIAjfb7/w/xBwA6AwkA3vj6/+/jEQCC9AgAp/YIAMT6xQD+/6UEUf7YATMAA/0S/jsBxv1mAv37ywCC9TsBk/JyA4X9XAmQ+XoK" +
            "GPmfBRP7JwWV+q4Dpf7WAQP/XAH3/WL/9f3WAsj+MAU1/BYEgPxsBaL8cASe/dMAP/+t/oP+Uf7g/aH8s/5g+7r+QPvi/637eP8C" +
            "/Iz+9vte/ff8Af6h/Rv+8v2E/h7+Iv92/sz+Rf6//t79l/7m/YP/tf2J/6D9NQDC/UYA+v3v/yD+JP/9/V7/G/5T/zL+Yv8w/vL/" +
            "x/1DAL39dP/9/VL/+P3K/1b+DwBG/v3/V/7z/3T+7P9x/nX/dv6I/3b+Zv/U/rn///4dAAH/awAD/zEAE//W/zz/dP85/9D/Q/9A" +
            "ABv/mwAr/24AR//d/2j/S/9v/03/S/8IAF7/ggAv/14ANv/L/03/gP9R/1H/V/+u/0z/QgA6/3UAF//v/yb/Zf9A/0P/Vf+1/1//" +
            "XQBn/8cAcf+fAHD/PwB1/y0AX/9WAG3/ogCR/5QAtv94AMv/VQDp/0cA/f88AP//dwD7/6oA8f+XAPP/cAA=",
        (0, 150) =>
            "AADo////FgD+/+b/AAACAP//CgAAAMn/AABSAP3/cv8AAJMAAAAEBP3/oCEFAIH49/9i3A4Ajxro/9YHGwBB7Nf/QhU3ABcxvv8C" +
            "CGUA+Ag7AIom4QlSBH4LwPPm9PEAfPoq+sAGl/Fw/xL5yv6Q8rkRNPPZG+f8Xwel9ycBUvwFCRX+DwOy/8v+fQAf/zL6qvmv+4/5" +
            "hPts/Tb5YvsF+FP84vqW/fH5w/0V/nL/Sv15/iz7VP/S/cb/gv1R/vH9kf0R/cn9rP05/fb9tP0U//L+lP6M/1r+aACH/wQAKv/i" +
            "/2z+of+C/hH/mf6x/sf+Cv71/tf9HP8l/c3+Kf1c/0b92v4r/R7/jP16/5b9eP/C/aj/hv1e/9T9rP+X/mH/9v6d/6T+fP+l/iz/" +
            "0f7Q/sf+BP8U/+r+Iv/A/kf/Of8i/zn/HP+3/iH/9v4N/13/Of9i/zv/S/8O/6j/Af/M/wv/xf/y/un/Df+L/yr/lf8Y//r/E/9R" +
            "AB//TgBK/zcAWv/V/0f/zv9Y/7z/TP+q/0f/nP9M/33/NP+H/0b/tv9R/+3/Qf/N/zf/tv8o/6f/Pf+d/3D/jP+4/4b/9/+y/w8A" +
            "3//p/8L/qv+5/4z/vv+R/97/qv8DALb/RACv/2AArP9rALr/fwC+/4sA2P+NAO3/cQDo/2gA6f9YAOH/VgA=",
        (0, 180) =>
            "AAAAAP7//v/8//z/AwADAPf/9/8IAAgA8P/w/xgAGADX/9f/JwAnAMj/yP8+AD4Arv+u/2cAZwDG/8b/DAoMCjsUOxSq96r3yfHJ" +
            "8S4DLgNuAm4C2P3Y/akUqRSNLY0tTgxODLH9sf3wD/AP4AXgBbP6s/rD+sP6I/kj+Zj3mPd09nT2vvi++A78Dvw5+jn6cPxw/GH/" +
            "Yf/f/N/8DP4M/j7+Pv7P/c/95vzm/Nn62fp3+3f7qPyo/Jb8lvx0/XT9nv6e/uH94f39/f39U/1T/Y/9j/1Y/lj+D/4P/tr92v1M" +
            "/Uz9H/4f/ij/KP/t/u3+nf+d//P/8//Q/9D/a/9r/9j+2P4L/wv/XP9c/wH/Af9y/nL+Sv5K/jn+Of6u/q7+5v7m/gz/DP8W/xb/" +
            "Cf8J/wz/DP9E/0T/hv+G/47/jv9A/0D/zf7N/rD+sP6W/pb+6P7o/lH/Uf+C/4L/Tf9N//7+/v4o/yj/HP8c/x//H/9U/1T/jP+M" +
            "/4z/jP9P/0//S/9L/4D/gP/x//H/HAAcACoAKgD2//b/qf+p/4f/h/9+/37/n/+f/6L/ov+W/5b/Uf9R/zf/N/9Z/1n/l/+X/7v/" +
            "u/+y/7L/r/+v/7H/sf/O/87/5P/k/wMAAwD9//3/7P/s/+v/6//y//L/HQAdAFQAVABvAG8AWABYAEcARwA=",
        (40, 0) =>
            "/////wIAAgD7//v//v/+/wQABAAFAAUA9//3/xUAFQDJ/8n/TwBPAHf/d//GAMYA7v7u/nQBdAEi/yL/bBJsElEOUQ53+3f7h+CH" +
            "4IDSgNKiH6IfviC+IMcvxy/FK8Urz/LP8lv3W/e0CrQKvQW9BWr6avoG/gb+4u3i7UD8QPzY+9j7cfFx8eMB4wEa+xr7Y/pj+iYA" +
            "JgDn++f7mgCaAEMBQwFN/k3+D/8P/9L90v0G/Qb9/////3f5d/mx/bH9NQE1Aez87PxJAUkBiQCJAAr+Cv5q/mr+Af8B/yv/K//P" +
            "/8//LP4s/q79rv09AD0ACAEIAab/pv9SAFIAQgBCAJ7+nv5w/XD9cvxy/CD8IPx8/Hz8ivyK/Ir8ivzj++P7Yvxi/Lr+uv7Z/tn+" +
            "Y/5j/mT+ZP6e/p7+yP3I/aT9pP0d/h3+ev56/sr+yv7r/uv+z/7P/qH+of4K/wr/T/9P/2H/Yf9J/0n/EP8Q/7n+uf7X/tf+HP8c" +
            "/7j/uP/U/9T/2v/a/57/nv9G/0b/a/9r/6//r//y//L/xf/F/7z/vP+W/5b/sP+w/woACgA3ADcAQQBBAPv/+/+S/5L/gP+A/6b/" +
            "pv/z//P/NAA0ACMAIwDW/9b/wf/B/8f/x/8EAAQASABIAFYAVgAuAC4A+P/4//3//f81ADUAjQCNAI0AjQA=",
        (40, 45) =>
            "AQDx/wAADwAAAO3/AADm//3/KwAAAI7/AADCAAEAxv4AAMYBAABn/v3/shkBAG8d/f8rAQMAiq4AAKbE//9nRP//VjL3/xRODgAo" +
            "J+3/hOkPAIIB1ADYAp4GlAF6BuX5GQLJ9LfxG+LO7ND4PwBO+M8LbPCdGowEcxbh+X4HZ/u3A+P8BQRF/rwCav9uAhoALwGY/Eb8" +
            "PfxC/9X89PyJ+5b7jf/d/8b7nfx9/LH8Mfvy/rkBZv7wAjoAwP19AXD+7gAf/xcCMQBvAR/+zf0s/zX+nP9m/nf79f2R/EH+bgCn" +
            "/dYAxv7e/sb/Rf0i/8X8W/5v/CH+NPtO/pz7XP2t/Xn+GP3sAEz8f//H/LH9yv5q/rv+/f5N/oX+NP+X/fT//PxY///8G/4m/TX+" +
            "xf1E/y3+2v8Z/mv/uv3p/rX9ov6O/dX+qP1a/839tv8I/t3/Of6l/7j98f6u/dH+tv0D/9D9vP89/mkAVv5gAGr+AwCj/o3/q/5O" +
            "/93+vf8a/x8Abv83AGn/4v9F/7b/N/9o/z7/ef9p/9T/oP/y/9b/GgCx/7n/hv8q/2X/L/+O/5v/vf8dALr/ewDC/xEAr/+C/6L/" +
            "ZP+g/9X/2v9MAAwAnAD8/3kA2/8sAKH/KgCx/z8Aw/9nAPf/owAkALIAEACCAOH/agC4/1YA0v98AOz/xgA=",
        (40, 135) =>
            "/f8CAAEABAD+/wUAAAD2/wAA///9//j///8GAP7//P//////AQD///7//AD+/9wT//9iGwAAbuQCAEzP/v+I/v//fQz5/0It///D" +
            "Ofr/sQUNANQA8//5DgkAwg5FAK8DcwVM9soKVvog/xz6Xe2r9VfwT/Q+Axn84BBJ+DMVO/k3DgX7nQUj+zQGcPzZBrn8uATOAYUD" +
            "df3IA0776AC4/Of9jf2e/CL8Yvxp/5b9t/xq/TD/x/25ARj8UQBy/CgASAEu/a0Au/sRAPL6DAD7/VT+ef2iACv88f/V/N79tv0W" +
            "/Un+rfzS/XX+mv1SAMv8pf8n/IX9i/wl/TD9Wf69/eL+dv4S/tj/Av4a/zD+9P5U/rj+2f05/2j9AwBc/tn/Hf8+/9H+sv5e/gn/" +
            "Jf4c/+j9Gf///Wb+Jf7Q/vT9Xf+Z/YX/lf00/03+Tf92/of/j/6k/9L+gP/C/jX/z/7l/nP+Ev94/o//g/7q/4n+9P99/rL/Qv5/" +
            "/3P+b/+y/qT/6f7J//P+3f8C/6f/KP+I/xb/Zf/1/p3/8v65/y3/DQBi/yoAev/h/4D/l/9h/3z/X/+h/2n/9P+A/zUAp/8NAMH/" +
            "4P/A/9P/ov/6/7j/FADw/y8AJAAYADQA7//r/+j/m/8cAJz/ZQDu/4kAMACCADgAjQAIAJEAzP+cANL/rAA=",
        (40, 180) =>
            "/P/8/wAAAAAAAAAA/f/9//v/+/8AAAAA/////wUABQD3//f/AwADAOr/6v8OAA4A5P/k/xkAGQDa/9r/LAAsAEMAQwCYCpgKbBRs" +
            "FPL18vW527nbe+577v0N/Q1WI1Yj+yP7IzcMNwyG/Yb9rwmvCbULtQszAzMDFAAUAJUAlQB1/XX9FPkU+RH6EfoZ/Bn8jPyM/Dv8" +
            "O/wG+wb7q/yr/Mb9xv2F+4X7kP2Q/eH+4f5w/3D/v/6//lz/XP9u/m7+Nfw1/I39jf00/jT+yf/J/8L+wv5x/XH9Z/1n/SP9I/3O" +
            "/c79fv5+/iX/Jf+l/qX+y/3L/Xv9e/3e/t7+8f7x/m/+b/7u/u7+4/7j/ub+5v5w/nD+Av4C/tD90P0C/gL+zf3N/cv9y/3M/cz9" +
            "8P3w/aL+ov4g/yD/Wf9Z/73+vf5N/k3+rv6u/hX/Ff/1/vX+BP8E/0H/Qf8O/w7/x/7H/tz+3P4z/zP/OP84//T+9P7g/uD+yP7I" +
            "/sr+yv4E/wT/Z/9n/5f/l/9p/2n/Nv82/zD/MP9T/1P/af9p/6//r//T/9P/t/+3/5P/k/+j/6P/7v/u/yAAIAAOAA4A0v/S/4P/" +
            "g/9f/1//lf+V/wAAAAAxADEAFwAXAOz/7P/B/8H/xP/E//j/+P8sACwACAAIAPD/8P/7//v/BQAFAD4APgA=",
        (90, 0) =>
            "/f/9/wYABgDp/+n/JwAnALz/vP9mAGYAcf9x/80AzQBO/07/cwlzCVUPVQ+bE5sTV/RX9GfUZ9TrEesRByAHIEwITAi/D78P3hDe" +
            "ELgNuA3hCeEJv/+//zb0NvSw+rD6w/nD+QH3AfcG+Qb5B/kH+dz83Py3/rf+rP+s/0r9Sv3EAMQAs/+z//D98P2b/Zv98vvy++77" +
            "7vvI/Mj8ZABkAI0AjQB0AHQA0/7T/gz9DP1k+2T74Pvg+/P98/2H/4f/S/9L/+r+6v6d/p3+Df4N/oH/gf/b/9v/Cv8K/yf+J/4z" +
            "/TP9OP44/jD/MP/2//b/bv9u/3n9ef3k/OT8Lf4t/vT+9P4W/xb/LwAvAOL+4v6F/oX+xP7E/hz+HP5z/XP9w/zD/Ob85vzJ/cn9" +
            "qP2o/b38vfy4/bj9df91/6v/q//q/ur+8P7w/hX/Ff/g/uD+W/5b/qz+rP5l/2X/y//L/6b/pv/x/vH+bP5s/u/+7/7b/9v/MAAw" +
            "AIP/g/9J/kn+FP4U/ub+5v7S/9L/MgAyAOv/6//Z/9n/GwAbACcAJwBdAF0AWwBbADMAMwDK/8r/h/+H/7f/t//6//r/RQBFAFkA" +
            "WQA1ADUACwALAAIAAgAsACwAbQBtAIYAhgBcAFwAKAAoAA4ADgALAAsAUQBRAIMAgwBqAGoALgAuACIAIgA=",
        _ => throw new ArgumentOutOfRangeException(nameof(azimuth))
    };
}
