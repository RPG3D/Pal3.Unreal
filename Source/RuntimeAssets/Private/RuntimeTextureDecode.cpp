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
			Data = P + 128;
			const int64 Length = Bytes.Num() - 128;
			const uint32 Flags = U32(P+80);
			if (Flags & 4)
			{
				if (!FMemory::Memcmp(P+84, "DXT1", 4)) Format = PF_DXT1;
				else if (!FMemory::Memcmp(P+84, "DXT3", 4)) Format = PF_DXT3;
				else if (!FMemory::Memcmp(P+84, "DXT5", 4)) Format = PF_DXT5;
				else return false;
				Block = Format == PF_DXT1 ? 8 : 16;
				Mips = int32(FMath::Max(1u, U32(P+28)));
				return int64((W+3)/4) * ((H+3)/4) * Block <= Length;
			}
			if (!(Flags & 0x40) || (U32(P+88) != 24 && U32(P+88) != 32)) return false;
			Stride = U32(P+88) / 8;
			Pitch = int32(FMath::Max(uint32(W * Stride), U32(P+20)));
			for (int32 I = 0; I < 4; ++I) Masks[I] = U32(P+92+I*4);
			return Pitch > 0 && int64(Pitch)*H <= Length;
		}

		bool CanUpload(const FCapabilities& Caps, int32 Length, bool bTopOnly, TArray<int32>& Offsets) const
		{
			if (!Block || W % 4 || H % 4) return false;
			if (!bTopOnly && (Mips < 2 ||
				Mips > 1 + int32(FMath::FloorLog2(uint32(FMath::Max(W,H)))))) return false;
			if (!(Format == PF_DXT1 ? Caps.BC1 : Format == PF_DXT3 ? Caps.BC2 : Caps.BC3)) return false;
			int32 Offset = 128;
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
			uint8 Table[8] = {};
			uint64 Codes = 0;
			if (S.Format == PF_DXT5)
			{
				Table[0] = P[0]; Table[1] = P[1]; Table[7] = 255;
				int32 Den = P[0] > P[1] ? 7 : 5;
				for (int32 I = 1; I < Den; ++I)
					Table[I+1] = ((Den-I)*P[0] + I*P[1]) / Den;
				Codes = U16(P+2) | (uint64(U32(P+4)) << 16);
			}
			for (int32 V = FMath::Max(Y, Rect.Min.Y); V < FMath::Min(Y+4, Rect.Max.Y); ++V)
			for (int32 U = FMath::Max(X, Rect.Min.X); U < FMath::Min(X+4, Rect.Max.X); ++U)
			{
				const int32 I = (V-Y)*4 + U-X;
				const int32 Index = (Bits >> (2*I)) & 3;
				uint8 A = Three && Index == 3 ? 0 : 255;
				if (S.Format == PF_DXT3) A = ((P[I/2] >> ((I&1)*4)) & 15)*17;
				if (S.Format == PF_DXT5) A = Table[(Codes >> (3*I)) & 7];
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

	void ReadBlocks(const FSurface& S, FIntRect Rect, FColor* Output, FRuntimeTextureInfo& Info)
	{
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
	FRuntimeTextureInfo& Info = Out.Info;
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
		if (Opt.bAllowCompressed && !Opt.bEncodeLinear && !Opt.bBlackMask &&
			Rect.Size() == FIntPoint(S.W,S.H) && S.CanUpload(Caps,File.Num(),Opt.bTopMipOnly,Out.Offsets))
		{
			ReadBlocks(S,Rect,nullptr,Info);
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
			ERawImageFormat::BGRA8, EGammaSpace::sRGB);
		Out.Images.Add(MoveTemp(Next));
	}
	Out.Info.MipCount = Out.Images.Num();
}
}
