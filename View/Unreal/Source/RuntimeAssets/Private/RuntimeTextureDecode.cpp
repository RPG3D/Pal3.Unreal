#include "RuntimeTextureDecode.h"

namespace RuntimeTexture
{
namespace
{
	uint16 U16(const uint8* P) { return uint16(P[0]) | (uint16(P[1]) << 8); }
	uint32 U32(const uint8* P) { return uint32(U16(P)) | (uint32(U16(P + 2)) << 16); }

	FColor Expand565(uint16 Value)
	{
		uint8 R = Value >> 11, G = (Value >> 5) & 63, B = Value & 31;
		return FColor((R << 3) | (R >> 2), (G << 2) | (G >> 4), (B << 3) | (B >> 2));
	}

	uint8 Channel(uint32 Value, uint32 Mask)
	{
		if (!Mask) return 0;
		return uint8(uint64(Value & Mask) * 255 / Mask);
	}

	struct FSurface
	{
		int32 W = 0, H = 0, Pitch = 0, Stride = 0;
		int32 Block = 0;
		EPixelFormat Format = PF_Unknown;
		const uint8* Data = nullptr;
		int32 DataOffset = 128;
		uint32 Masks[4] = {};
		int32 Mips = 1;

		bool ReadHeader(TConstArrayView<uint8> Bytes, int32 Limit)
		{
			const uint8* P = Bytes.GetData();
			if (Bytes.Num() < 128 || FMemory::Memcmp(P, "DDS ", 4) || U32(P+4) != 124 ||
				U32(P+76) != 32 || (U32(P+112) & 0x200200)) return false;
			W = int32(U32(P+16));
			H = int32(U32(P+12));
			if (W <= 0 || H <= 0 || W > Limit || H > Limit) return false;
			Data = P + DataOffset;
			const uint32 Flags = U32(P+80);
			if (Flags & 4)
			{
				if (!FMemory::Memcmp(P+84, "DXT1", 4)) Format = PF_DXT1;
				else if (!FMemory::Memcmp(P+84, "DXT3", 4)) Format = PF_DXT3;
				else if (!FMemory::Memcmp(P+84, "DXT5", 4)) Format = PF_DXT5;
				else if (!FMemory::Memcmp(P+84, "ATI2", 4) || !FMemory::Memcmp(P+84, "BC5U", 4))
					Format = PF_BC5;
				else if (!FMemory::Memcmp(P+84, "DX10", 4))
				{
					// DDS_HEADER_DXT10: BC5_UNORM, TEXTURE2D, one non-cube image.
					// Neither BC5_SNORM nor typeless BC5 can be interpreted as UNORM.
					if (Bytes.Num() < 148 || U32(P+128) != 83 || U32(P+132) != 3 ||
						(U32(P+136) & 4) || U32(P+140) != 1) return false;
					Format = PF_BC5;
					DataOffset = 148;
					Data = P + DataOffset;
				}
				else return false;
				Block = Format == PF_DXT1 ? 8 : 16;
				Mips = int32(FMath::Max(1u, U32(P+28)));
				return int64((W+3)/4) * ((H+3)/4) * Block <= Bytes.Num() - DataOffset;
			}
			if (!(Flags & 0x40) || (U32(P+88) != 24 && U32(P+88) != 32)) return false;
			Stride = U32(P+88) / 8;
			Pitch = int32(FMath::Max(uint32(W * Stride), U32(P+20)));
			for (int32 I = 0; I < 4; ++I) Masks[I] = U32(P+92+I*4);
			return Pitch > 0 && int64(Pitch)*H <= Bytes.Num() - DataOffset;
		}

		bool CanUpload(const FCapabilities& Caps) const
		{
			if (W % 4 || H % 4) return false;
			switch (Format)
			{
			case PF_DXT1: return Caps.BC1;
			case PF_DXT3: return Caps.BC2;
			case PF_DXT5: return Caps.BC3;
			case PF_BC5:  return Caps.BC5;
			default: return false;
			}
		}

		bool MipOffsets(int32 Length, bool bTopOnly, TArray<int32>& Offsets) const
		{
			if (!bTopOnly && (Mips < 2 ||
				Mips > 1 + int32(FMath::FloorLog2(uint32(FMath::Max(W,H)))))) return false;
			int32 Offset = DataOffset;
			for (int32 I = 0; I < (bTopOnly ? 1 : Mips); ++I)
			{
				int32 MW = FMath::Max(1, W >> I), MH = FMath::Max(1, H >> I);
				int32 Size = ((MW+3)/4) * ((MH+3)/4) * Block;
				if (Size > Length - Offset) return false;
				Offsets.Add(Offset);
				Offset += Size;
			}
			Offsets.Add(Offset);
			return true;
		}
	};

	// A BC3 alpha plane and each of the two independent BC5 channels use
	// the same eight values and sixteen little-endian three-bit selectors.
	struct FUnormBlock
	{
		uint8 Table[8] = {};
		uint64 Codes = 0;

		void Read(const uint8* P)
		{
			Table[0] = P[0]; Table[1] = P[1]; Table[6] = 0; Table[7] = 255;
			const int32 Den = P[0] > P[1] ? 7 : 5;
			for (int32 I = 1; I < Den; ++I)
				Table[I+1] = ((Den-I)*P[0] + I*P[1]) / Den;
			Codes = U16(P+2) | (uint64(U32(P+4)) << 16);
		}

		uint8 At(int32 I) const { return Table[(Codes >> (3*I)) & 7]; }
	};

	void DecodeBC5(const uint8* Data, int32 Width, FIntRect Rect, FImage& Image, bool bBlack)
	{
		Image.Init(Rect.Width(), Rect.Height(), ERawImageFormat::BGRA8, EGammaSpace::Linear);
		auto Pixels = Image.AsBGRA8();
		if (bBlack)
		{
			for (FColor& Pixel : Pixels) Pixel = FColor::Black;
			return;
		}
		for (int32 Y = Rect.Min.Y & ~3; Y < Rect.Max.Y; Y += 4)
		for (int32 X = Rect.Min.X & ~3; X < Rect.Max.X; X += 4)
		{
			const uint8* P = Data + ((Y/4)*((Width+3)/4) + X/4)*16;
			FUnormBlock R, G;
			R.Read(P);
			G.Read(P+8);
			for (int32 V = FMath::Max(Y, Rect.Min.Y); V < FMath::Min(Y+4, Rect.Max.Y); ++V)
			for (int32 U = FMath::Max(X, Rect.Min.X); U < FMath::Min(X+4, Rect.Max.X); ++U)
			{
				const int32 I = (V-Y)*4 + U-X;
				Pixels[(V-Rect.Min.Y)*Rect.Width()+U-Rect.Min.X] = FColor(R.At(I), G.At(I), 0, 255);
			}
		}
	}

	struct FAlpha
	{
		int32 Min = MAX_int32, Max = -1, Partial = 0;
		bool Clear = false, Cutout = false;
		void Add(int32 X, uint8 A)
		{
			Clear |= A == 0;
			Cutout |= A < 128;
			Partial += A < 255;
			if (A > 32)
			{
				Min = FMath::Min(X, Min);
				Max = FMath::Max(X, Max);
			}
		}
		void Finish(FRuntimeTextureInfo& Info) const
		{
			Info.bHasAlpha = Partial != 0;
			Info.bUsesAlphaCutout = Cutout;
			Info.bUsesAlphaBlend = !Clear && Partial > Info.Width * Info.Height / 2;
			Info.VisibleWidth = Max < Min ? 0 : Max - Min + 1;
		}
	};

	// Decode just the requested rectangle. The compressed upload path only
	// examines alpha, without expanding the color planes to an RGBA buffer.
	template <typename Visitor>
	void VisitBlocks(const FSurface& S, FIntRect Rect, FColor* Output, Visitor VisitAlpha)
	{
		for (int32 Y = Rect.Min.Y & ~3; Y < Rect.Max.Y; Y += 4)
		for (int32 X = Rect.Min.X & ~3; X < Rect.Max.X; X += 4)
		{
			const uint8* P = S.Data + ((Y/4)*((S.W+3)/4) + X/4)*S.Block;
			const uint8* C = P + S.Block - 8;
			const bool Three = S.Block == 8 && U16(C) <= U16(C+2);
			uint32 Bits = U32(C+4);
			FColor Palette[4];
			if (Output)
			{
				FColor A = Expand565(U16(C)), B = Expand565(U16(C+2));
				Palette[0] = A;
				Palette[1] = B;
				if (Three)
				{
					Palette[2] = FColor((A.R+B.R)/2, (A.G+B.G)/2, (A.B+B.B)/2);
					Palette[3] = FColor::Transparent;
				}
				else
				{
					Palette[2] = FColor((2*A.R+B.R)/3, (2*A.G+B.G)/3, (2*A.B+B.B)/3);
					Palette[3] = FColor((A.R+2*B.R)/3, (A.G+2*B.G)/3, (A.B+2*B.B)/3);
				}
			}
			FUnormBlock Alpha;
			if (S.Format == PF_DXT5) Alpha.Read(P);
			for (int32 V = FMath::Max(Y, Rect.Min.Y); V < FMath::Min(Y+4, Rect.Max.Y); ++V)
			for (int32 U = FMath::Max(X, Rect.Min.X); U < FMath::Min(X+4, Rect.Max.X); ++U)
			{
				const int32 I = (V-Y)*4 + U-X;
				const int32 Index = (Bits >> (2*I)) & 3;
				uint8 A = Three && Index == 3 ? 0 : 255;
				if (S.Format == PF_DXT3) A = ((P[I/2] >> ((I&1)*4)) & 15)*17;
				if (S.Format == PF_DXT5) A = Alpha.At(I);
				if (Output)
				{
					FColor& Pixel = Output[(V-Rect.Min.Y)*Rect.Width()+U-Rect.Min.X];
					Pixel = Palette[Index];
					Pixel.A = A;
				}
				VisitAlpha(U, V, A);
			}
		}
	}

	// Full BC1 surfaces only have binary coverage. A selector of 3 is
	// transparent exactly in three-colour mode. Inspect sixteen texels per
	// word, retaining the original corner and occupied-column statistics.
	void ScanBC1(const FSurface& S, FRuntimeTextureInfo& Info)
	{
		const uint8* Block = S.Data;
		bool Clear = false;
		int32 MinX = S.W, MaxX = -1;
		for (int32 Y = 0; Y < S.H; Y += 4)
		for (int32 X = 0; X < S.W; X += 4, Block += 8)
		{
			const uint32 Bits = U32(Block+4);
			const uint32 Holes = U16(Block)<=U16(Block+2) ? Bits & (Bits>>1) & 0x55555555u : 0u;
			Clear |= Holes != 0;
			if (Holes != 0x55555555u && (X<MinX || X+3>MaxX))
			{
				for (int32 I=0; I<4; ++I)
				{
					const uint32 Column = 0x01010101u << (2*I);
					if ((Holes & Column) == Column) continue;
					MinX = FMath::Min(MinX,X+I);
					MaxX = FMath::Max(MaxX,X+I);
				}
			}
			if (Y+4 == S.H && X+4 == S.W) Info.bTransparentCorner = (Holes & 0x40000000u) != 0;
		}
		Info.bHasAlpha = Info.bUsesAlphaCutout = Clear;
		Info.bUsesAlphaBlend = false;
		Info.VisibleWidth = MaxX<MinX ? 0 : MaxX-MinX+1;
	}

	void ReadBlocks(const FSurface& S, FIntRect Rect, FColor* Output, FRuntimeTextureInfo& Info)
	{
		if (!Output && S.Format==PF_DXT1 && Rect==FIntRect(0,0,S.W,S.H) && (S.W|S.H)%4==0)
		{
			ScanBC1(S,Info);
			return;
		}
		FAlpha Alpha;
		VisitBlocks(S, Rect, Output, [&](int32 U, int32, uint8 A)
		{
			Alpha.Add(U-Rect.Min.X, A);
			Info.bTransparentCorner = A == 0;
		});
		Alpha.Finish(Info);
	}

	bool ReadTga(TConstArrayView<uint8> Bytes, int32 Limit, FImage& Image)
	{
		if (Bytes.Num() < 18 || Bytes[1] || (Bytes[2] != 2 && Bytes[2] != 10) ||
			(Bytes[16] != 24 && Bytes[16] != 32)) return false;
		int32 W = U16(Bytes.GetData()+12), H = U16(Bytes.GetData()+14);
		int32 Pos = 18 + Bytes[0], Stride = Bytes[16]/8;
		bool Rle = Bytes[2] == 10;
		if (!W || !H || W > Limit || H > Limit || int64(W)*H > 16777216 ||
			Pos > Bytes.Num() || (!Rle && int64(W)*H*Stride > Bytes.Num()-Pos)) return false;
		Image.Init(W,H,ERawImageFormat::BGRA8,EGammaSpace::sRGB);
		auto Pixels = Image.AsBGRA8();
		for (int32 Done = 0; Done < W*H;)
		{
			if (Pos >= Bytes.Num()) return false;
			uint8 Packet = Rle ? Bytes[Pos++] : 0;
			int32 Count = 1 + (Packet & 127);
			if (Count > W*H - Done || (Packet & 128 ? 1 : Count)*Stride > Bytes.Num()-Pos) return false;
			for (int32 I = 0; I < Count; ++I, ++Done)
			{
				int32 X = Done % W, Y = Done / W;
				if (Bytes[17] & 16) X = W-1-X;
				if (!(Bytes[17] & 32)) Y = H-1-Y;
				Pixels[Y*W+X] = FColor(Bytes[Pos+2], Bytes[Pos+1], Bytes[Pos], Stride == 4 ? Bytes[Pos+3] : 255);
				if (!(Packet & 128) || I == Count-1) Pos += Stride;
			}
		}
		return true;
	}

	bool Region(const FRuntimeTextureOptions& Opt, int32 W, int32 H, FIntRect& Rect)
	{
		const FVector4& R = Opt.Region;
		if (R == FVector4(0,0,0,0))
		{
			Rect = FIntRect(0,0,W,H);
			return true;
		}
		if (R.ContainsNaN() || R.X < 0 || R.Y < 0 || R.Z <= 0 || R.W <= 0) return false;
		const double SX = Opt.bNormalizedRegion ? W : 1;
		const double SY = Opt.bNormalizedRegion ? H : 1;
		if ((R.X+R.Z)*SX > W+0.01 || (R.Y+R.W)*SY > H+0.01) return false;
		Rect = FIntRect(FMath::RoundToInt(R.X*SX), FMath::RoundToInt(R.Y*SY),
			FMath::RoundToInt((R.X+R.Z)*SX), FMath::RoundToInt((R.Y+R.W)*SY));
		return Rect.Width() > 0 && Rect.Height() > 0;
	}
}

// Describe the original block chain without expanding all of it on load.
// The base level may already be capped by the caller. Offset accounting for
// omitted levels belongs to the provider, not the archive decompressor.
bool PrepareStream(TArray<uint8>& Bytes, const FRuntimeTextureOptions& Opt,
	const FCapabilities& Caps, FPrepared& Out)
{
	FSurface S;
	if (!Opt.bAllowCompressed || Opt.bTopMipOnly || Opt.bBlackMask || Opt.Region != FVector4(0,0,0,0) ||
		!S.ReadHeader(Bytes, Caps.MaxDimension) || !S.Block || S.Mips < 8 ||
		int64(S.W)*S.H > 16777216 || !FMath::IsPowerOfTwo(S.W) || !FMath::IsPowerOfTwo(S.H) ||
		S.Mips != 1+int32(FMath::FloorLog2(uint32(FMath::Max(S.W,S.H))))) return false;

	Out = FPrepared();
	if (!S.MipOffsets(Bytes.Num(),false,Out.Offsets) || Out.Offsets.Last()!=Bytes.Num()) return false;
	Out.SourceMipBias = Opt.SourceMipBias;
	Out.FirstSourceMip = Opt.FirstSourceMip;
	Out.bCharacterPriority = Opt.bCharacterPriority;
	Out.Format = S.Format;
	Out.bSRGB = S.Format != PF_BC5;
	Out.bEncodeLinear = Opt.bEncodeLinear && Out.bSRGB;
	Out.Info.Width = S.W;
	Out.Info.Height = S.H;
	Out.Info.MipCount = S.Mips;
	if (S.Format == PF_BC5) Out.Info.VisibleWidth = S.W;
	else ReadBlocks(S,FIntRect(0,0,S.W,S.H),nullptr,Out.Info);
	// BC1 is sampled as RGB on some Vulkan devices. Alpha in a deferred
	// source level must influence the format before the first upload.
	if (Opt.bStreamTailOnly && S.Format==PF_DXT1 && Opt.bSourcePunchThrough)
	{
		Out.Info.bHasAlpha = true;
		Out.Info.bUsesAlphaCutout = true;
	}
	Out.bExpand = Out.bEncodeLinear || !S.CanUpload(Caps) || (S.Format==PF_DXT1 && Out.Info.bHasAlpha);
	Out.Info.bBlockCompressed = !Out.bExpand;
	Out.Blocks = MoveTemp(Bytes);
	return true;
}

bool ExpandStreamMip(EPixelFormat Source, bool bEncodeLinear, int32 W, int32 H,
	TConstArrayView<uint8> Blocks, FImage& Image)
{
	if (W<=0 || H<=0 || W>8192 || H>8192 || int64(W)*H>16777216 ||
		(Source!=PF_BC5 && Source!=PF_DXT1 && Source!=PF_DXT3 && Source!=PF_DXT5)) return false;
	FSurface S;
	S.W = W;
	S.H = H;
	S.Format = Source;
	S.Block = Source==PF_DXT1 ? 8 : 16;
	if (Blocks.Num()!=((W+3)/4)*((H+3)/4)*S.Block) return false;
	S.Data = Blocks.GetData();
	if (Source==PF_BC5)
	{
		DecodeBC5(S.Data,W,FIntRect(0,0,W,H),Image,false);
		return true;
	}
	Image.Init(W,H,ERawImageFormat::BGRA8,EGammaSpace::sRGB);
	auto Pixels = Image.AsBGRA8();
	VisitBlocks(S,FIntRect(0,0,W,H),Pixels.GetData(),[](int32,int32,uint8){});
	if (bEncodeLinear)
		for (FColor& C : Pixels) C = C.ReinterpretAsLinear().ToFColorSRGB();
	return true;
}

void GetAtlasBounds(const FPrepared& Image, TConstArrayView<FVector4> Regions,
	uint8 MinAlpha, int32 Padding, TArray<FVector4>& Bounds)
{
	TRACE_CPUPROFILER_EVENT_SCOPE(RuntimeTexture_AtlasBounds);
	Bounds.Reset(Regions.Num());
	for (const FVector4& Frame : Regions)
	{
		FVector4& Result = Bounds.Add_GetRef(Frame);
		if (!Image.Info.bHasAlpha || Frame.ContainsNaN() || Frame.X < 0 || Frame.Y < 0 ||
			Frame.Z > 1 || Frame.W > 1 || Frame.X >= Frame.Z || Frame.Y >= Frame.W) continue;

		FVector4 Extent(1, 1, 0, 0);
		for (int32 Level = 0; Level < Image.Info.MipCount; ++Level)
		{
			const int32 W = FMath::Max(1, Image.Info.Width >> Level);
			const int32 H = FMath::Max(1, Image.Info.Height >> Level);
			// A bilinear tap can cross the frame boundary. Union all mips so
			// that geometry never changes with distance or viewing angle.
			const FIntRect Scan(FMath::Max(0, FMath::FloorToInt(Frame.X * W - 0.5)),
				FMath::Max(0, FMath::FloorToInt(Frame.Y * H - 0.5)),
				FMath::Min(W, FMath::CeilToInt(Frame.Z * W + 0.5)),
				FMath::Min(H, FMath::CeilToInt(Frame.W * H + 0.5)));
			FIntRect Hit(W, H, 0, 0);
			// Keep every nonzero source texel. At lower resolutions even
			// transparent source areas can become visible after filtering.
			const uint8 Threshold = Level == 0 && MinAlpha > 0 ? 1 : MinAlpha;
			auto Include = [&](int32 X, int32 Y, uint8 Alpha)
			{
				if (Alpha < Threshold) return;
				Hit.Min.X = FMath::Min(Hit.Min.X, X);
				Hit.Min.Y = FMath::Min(Hit.Min.Y, Y);
				Hit.Max.X = FMath::Max(Hit.Max.X, X + 1);
				Hit.Max.Y = FMath::Max(Hit.Max.Y, Y + 1);
			};
			if (Image.Info.bBlockCompressed)
			{
				FSurface S;
				S.W = W;
				S.H = H;
				S.Format = Image.Format;
				S.Block = S.Format == PF_DXT1 ? 8 : 16;
				S.Data = Image.Blocks.GetData() + Image.Offsets[Level];
				VisitBlocks(S, Scan, nullptr, Include);
			}
			else
			{
				const auto Pixels = Image.Images[Level].AsBGRA8();
				for (int32 Y = Scan.Min.Y; Y < Scan.Max.Y; ++Y)
				for (int32 X = Scan.Min.X; X < Scan.Max.X; ++X)
					Include(X, Y, Pixels[Y * W + X].A);
			}
			if (Hit.Min.X >= Hit.Max.X) continue;
			const double Guard = Level == 0 ? FMath::Max(0.5, double(Padding)) : 0.5;
			Extent.X = FMath::Min(Extent.X, (Hit.Min.X - Guard) / W);
			Extent.Y = FMath::Min(Extent.Y, (Hit.Min.Y - Guard) / H);
			Extent.Z = FMath::Max(Extent.Z, (Hit.Max.X + Guard) / W);
			Extent.W = FMath::Max(Extent.W, (Hit.Max.Y + Guard) / H);
		}
		if (Extent.X < Extent.Z && Extent.Y < Extent.W)
			Result = FVector4(FMath::Max(Frame.X, Extent.X), FMath::Max(Frame.Y, Extent.Y),
				FMath::Min(Frame.Z, Extent.Z), FMath::Min(Frame.W, Extent.W));
	}
}

bool Decode(TArray<uint8>&& File, bool bTga, const FRuntimeTextureOptions& Opt,
	const FCapabilities& Caps, FPrepared& Out)
{
	Out = FPrepared();
	Out.bDiscardAfterUpload = Opt.bDiscardAfterUpload;
	Out.SourceMipBias = Opt.SourceMipBias;
	FRuntimeTextureInfo& Info = Out.Info;
	// Linear DXGI_FORMAT_R16_FLOAT. Preserve authored mips and precision.
	const uint8* Header = File.GetData();
	if (!bTga && File.Num() >= 148 && !FMemory::Memcmp(Header, "DDS ", 4) &&
		!FMemory::Memcmp(Header+84, "DX10", 4) && U32(Header+128) == 54)
	{
		int32 W = int32(U32(Header+16)), H = int32(U32(Header+12));
		if (!Caps.R16F || W <= 0 || H <= 0 || W > Caps.MaxDimension || H > Caps.MaxDimension ||
			U32(Header+4)!=124 || U32(Header+76)!=32 || U32(Header+132)!=3 || U32(Header+140)!=1 || (U32(Header+136)&4) ||
			Opt.bBlackMask || Opt.bEncodeLinear || Opt.Region != FVector4(0,0,0,0)) return false;
		const uint32 Count = Opt.bTopMipOnly ? 1u : FMath::Max(1u,U32(Header+28));
		if (Count > 1u+FMath::FloorLog2(uint32(FMath::Max(W,H)))) return false;
		int32 Offset = 148;
		Out.Offsets.Add(Offset);
		Info.Width = Info.VisibleWidth = W;
		Info.Height = H;
		for (uint32 I=0; I<Count; ++I)
		{
			const int64 Bytes = int64(W)*H*2;
			if (Bytes > File.Num()-Offset) return false;
			Offset += int32(Bytes);
			Out.Offsets.Add(Offset);
			W = FMath::Max(1,W/2);
			H = FMath::Max(1,H/2);
		}
		Info.MipCount = int32(Count);
		Out.Blocks = MoveTemp(File);
		Out.Format = PF_R16F;
		Out.bSRGB = false;
		return true;
	}
	FImage Image;
	if (bTga)
	{
		if (Opt.Region != FVector4(0,0,0,0) || !ReadTga(File, Caps.MaxDimension, Image)) return false;
		Info.Width = Image.SizeX; Info.Height = Image.SizeY;
	}
	else
	{
		FSurface S;
		FIntRect Rect;
		if (!S.ReadHeader(File, Caps.MaxDimension) || !Region(Opt,S.W,S.H,Rect) ||
			int64(Rect.Width()) * Rect.Height() > 16777216) return false;
		Info.Width = Rect.Width(); Info.Height = Rect.Height();
		const bool bBC5 = S.Format == PF_BC5;
		if (bBC5)
		{
			// BC5 is linear RG with implicit opaque alpha. Do not scan it as BC3
			// or apply a gamma transform, even when bEncodeLinear is requested.
			Out.bSRGB = false;
			Info.VisibleWidth = Info.Width;
		}
		const bool bDirect = Opt.bAllowCompressed && (bBC5 || !Opt.bEncodeLinear) && S.CanUpload(Caps);
		const bool bHaveMips = (bDirect || bBC5) && !Opt.bBlackMask && Rect.Size() == FIntPoint(S.W,S.H) &&
			S.MipOffsets(File.Num(),Opt.bTopMipOnly,Out.Offsets);
		if (bDirect && bHaveMips)
		{
			if (!bBC5) ReadBlocks(S,Rect,nullptr,Info);
			// UE maps PF_DXT1 to BC1_RGB on Vulkan, which loses punch-through alpha.
			if (S.Format != PF_DXT1 || !Info.bHasAlpha)
			{
				Out.Format = S.Format;
				Out.Blocks = MoveTemp(File);
				Info.MipCount = Out.Offsets.Num() - 1;
				Info.bBlockCompressed = true;
				return true;
			}
		}
		if (bBC5)
		{
			if (bHaveMips)
			{
				// Match hardware sampling of authored mips, including tails
				// smaller than a block, on RHIs without native BC5 support.
				Out.Format = PF_B8G8R8A8;
				Info.MipCount = Out.Offsets.Num()-1;
				for (int32 Level = 0; Level < Info.MipCount; ++Level)
				{
					const int32 W = FMath::Max(1,S.W >> Level), H = FMath::Max(1,S.H >> Level);
					DecodeBC5(File.GetData()+Out.Offsets[Level], W, FIntRect(0,0,W,H), Out.Images.AddDefaulted_GetRef(), false);
				}
			}
			else
			{
				DecodeBC5(S.Data, S.W, Rect, Image, Opt.bBlackMask);
				BuildMips(MoveTemp(Image), Out, Opt.bTopMipOnly);
			}
			Out.Offsets.Reset();
			return true;
		}
		Image.Init(Info.Width,Info.Height,ERawImageFormat::BGRA8,EGammaSpace::sRGB);
		auto Pixels = Image.AsBGRA8();
		if (S.Block) ReadBlocks(S,Rect,Pixels.GetData(),Info);
		else
		{
			for (int32 Y = 0; Y < Info.Height; ++Y)
			for (int32 X = 0; X < Info.Width; ++X)
			{
				const uint8* P = S.Data + (Y+Rect.Min.Y)*S.Pitch + (X+Rect.Min.X)*S.Stride;
				uint32 V = S.Stride == 4 ? U32(P) : (U16(P) | uint32(P[2]) << 16);
				Pixels[Y*Info.Width+X] = FColor(Channel(V,S.Masks[0]), Channel(V,S.Masks[1]),
					Channel(V,S.Masks[2]), S.Masks[3] ? Channel(V,S.Masks[3]) : 255);
			}
		}
	}
	File.Empty();
	auto Pixels = Image.AsBGRA8();
	FAlpha Alpha;
	for (int32 I = 0; I < Pixels.Num(); ++I)
	{
		FColor& C = Pixels[I];
		if (Opt.bBlackMask) C.R = C.G = C.B = 0;
		else if (Opt.bEncodeLinear) C = C.ReinterpretAsLinear().ToFColorSRGB();
		Alpha.Add(I % Info.Width, C.A);
	}
	Alpha.Finish(Info);
	Info.bTransparentCorner = Pixels.Last().A == 0;
	BuildMips(MoveTemp(Image), Out, Opt.bTopMipOnly);
	return true;
}

void BuildMips(FImage&& Image, FPrepared& Out, bool bTopOnly)
{
	Out.Info.Width = Image.SizeX;
	Out.Info.Height = Image.SizeY;
	Out.Format = PF_B8G8R8A8;
	Out.Images.Add(MoveTemp(Image));
	while (!bTopOnly && (Out.Images.Last().SizeX > 1 || Out.Images.Last().SizeY > 1))
	{
		const FImage& Prev = Out.Images.Last();
		FImage Next;
		FImageCore::ResizeImageAllocDest(Prev, Next, FMath::Max(1, Prev.SizeX/2), FMath::Max(1, Prev.SizeY/2),
			ERawImageFormat::BGRA8, Out.bSRGB ? EGammaSpace::sRGB : EGammaSpace::Linear);
		Out.Images.Add(MoveTemp(Next));
	}
	Out.Info.MipCount = Out.Images.Num();
}
}
